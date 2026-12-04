using System.Text.Json;
using Reviteer.Contracts;
using Reviteer.Desktop.Features.ConversionPipeline;
using Reviteer.Desktop.Features.RevitIpc;
using Reviteer.Enrichment.Features.PreflightDiagnostics;

namespace Reviteer.Desktop.Features.ScopedMcp;

public sealed class BuildStartMcpTool(
    McpScopeRegistry registry,
    PreviewSession session,
    OverrideStore overrideStore,
    ConversionJobs conversionJobs,
    IRevitReadinessService readinessService) : IScopedMcpTool
{
    public McpToolDescriptor Descriptor { get; } = new(
        Name: "reviteer.build.start",
        Description: "Start an idempotent, revision-bound Revit build after explicit user approval and immediate Revit readiness recheck.",
        IsMutation: true,
        RequiresUserApproval: true);

    public async Task<McpToolCallResponse> ExecuteAsync(McpToolCallRequest request, CancellationToken cancellationToken)
    {
        var args = string.IsNullOrWhiteSpace(request.ArgumentsJson)
            ? throw new McpToolException("INVALID_ARGUMENT", "ArgumentsJson is required.")
            : JsonSerializer.Deserialize<McpStartBuildRequest>(request.ArgumentsJson, ScopedMcpInputGuard.WebInputOptions)
              ?? throw new McpToolException("INVALID_ARGUMENT", "ArgumentsJson is invalid.");

        var scope = registry.ResolveFileScope(args.FileScopeId);
        var idempotencyKey = string.IsNullOrWhiteSpace(request.IdempotencyKey) ? args.IdempotencyKey : request.IdempotencyKey;
        if (!string.IsNullOrWhiteSpace(idempotencyKey))
        {
            var validatedKey = ScopedMcpInputGuard.ValidateOpaqueId(idempotencyKey, "INVALID_ARGUMENT", nameof(args.IdempotencyKey));
            if (registry.TryGetBuildIdempotent(scope.FileScopeId, args.ExpectedRevision, args.ExpectedFingerprint, validatedKey, out var existing)
                && existing is not null)
            {
                var deduped = existing with { Deduplicated = true };
                return new McpToolCallResponse(
                    Ok: true,
                    ToolName: Descriptor.Name,
                    PayloadJson: JsonSerializer.Serialize(deduped, ReviteerJsonContext.Default.McpStartBuildResponse));
            }
            idempotencyKey = validatedKey;
        }

        var (_, activeRequest, preview, generation) = ActivePreviewScopeHelper.CaptureValidated(
            registry, session, scope.FileScopeId, args.ExpectedRevision, args.ExpectedFingerprint);

        var settings = await overrideStore.LoadAsync(activeRequest, cancellationToken).ConfigureAwait(false);
        var hasPartialContent =
            preview.Diagnostics.Any(p => p.Severity != PreflightSeverity.Green)
            || preview.Warnings.Any(w =>
                w.StartsWith("Unmapped layer:", StringComparison.OrdinalIgnoreCase)
                || w.StartsWith("Unhosted opening:", StringComparison.OrdinalIgnoreCase)
                || w.StartsWith("Curved polyline skipped:", StringComparison.OrdinalIgnoreCase))
            || (settings.ExcludedElementIds is { Count: > 0 });

        if (hasPartialContent && !args.AllowPartialExport)
        {
            throw new McpToolException("PARTIAL_EXPORT_APPROVAL_REQUIRED", "Partial export acknowledgment is required because unresolved or excluded items exist.");
        }

        registry.ValidateBuildApproval(
            scope.FileScopeId,
            generation,
            preview.Fingerprint!,
            args.ApprovalToken,
            requiresPartialExportConsent: hasPartialContent);

        var readiness = await readinessService.CheckAsync(cancellationToken).ConfigureAwait(false);
        if (!readiness.Ready)
        {
            var reason = readiness.BlockingReasons.Count > 0 ? readiness.BlockingReasons[0] : "RevitBridge is not ready.";
            throw new McpToolException(readiness.Connected ? "REVIT_NOT_READY" : "REVIT_NOT_CONNECTED", reason);
        }

        var internalJobId = Guid.NewGuid().ToString("N");
        var buildRequest = activeRequest with
        {
            OverwriteExisting = args.OverwriteExisting,
            ReviewedFingerprint = preview.Fingerprint,
            JobId = internalJobId
        };

        string startedId;
        try
        {
            startedId = conversionJobs.Start(buildRequest);
        }
        catch (InvalidOperationException ex) when (ex.Message == "CONVERSION_ALREADY_RUNNING")
        {
            throw new McpToolException("CONVERSION_ALREADY_RUNNING", "Another Revit build job is currently running.");
        }

        var jobBinding = registry.RegisterJob(scope.FileScopeId, startedId, buildRequest.OutputPath);
        var response = new McpStartBuildResponse(
            JobScopeId: jobBinding.JobScopeId,
            FileScopeId: scope.FileScopeId,
            ApprovedRevision: generation,
            ApprovedFingerprint: preview.Fingerprint!,
            Status: "running",
            Deduplicated: false);

        if (!string.IsNullOrWhiteSpace(idempotencyKey))
        {
            registry.RecordBuildIdempotent(scope.FileScopeId, generation, preview.Fingerprint!, idempotencyKey, response);
        }

        return new McpToolCallResponse(
            Ok: true,
            ToolName: Descriptor.Name,
            PayloadJson: JsonSerializer.Serialize(response, ReviteerJsonContext.Default.McpStartBuildResponse));
    }
}

public sealed class BuildStatusMcpTool(
    McpScopeRegistry registry,
    ConversionJobs conversionJobs) : IScopedMcpTool
{
    public McpToolDescriptor Descriptor { get; } = new(
        Name: "reviteer.build.status",
        Description: "Check status, progress, outcome, and committed element counts for an authorized build job.",
        IsMutation: false,
        RequiresUserApproval: false);

    public Task<McpToolCallResponse> ExecuteAsync(McpToolCallRequest request, CancellationToken cancellationToken)
    {
        var args = string.IsNullOrWhiteSpace(request.ArgumentsJson)
            ? throw new McpToolException("INVALID_ARGUMENT", "ArgumentsJson with jobScopeId is required.")
            : JsonSerializer.Deserialize<McpBuildStatusRequest>(request.ArgumentsJson, ScopedMcpInputGuard.WebInputOptions)
              ?? throw new McpToolException("INVALID_ARGUMENT", "ArgumentsJson is invalid.");

        var binding = registry.ResolveJobScope(args.JobScopeId);
        ConversionJobSnapshot snapshot;
        try
        {
            snapshot = conversionJobs.Poll(binding.InternalJobId);
        }
        catch (KeyNotFoundException)
        {
            throw new McpToolException("JOB_NOT_FOUND", $"Conversion job '{binding.JobScopeId}' is no longer retained.");
        }

        var (_, _, _, conversion, _, _, _, _) = snapshot;
        var committed = (conversion?.Build.Passes ?? [])
            .Select(p => new McpPassCommittedCount(p.PassName, p.PlannedCount, p.CreatedCount, p.SkippedCount))
            .ToArray();
        var totalPlanned = committed.Sum(c => c.PlannedCount);
        var totalCreated = committed.Sum(c => c.CreatedCount);
        var totalSkipped = committed.Sum(c => c.SkippedCount);

        var latestProgress = snapshot.Progress.Count > 0 ? snapshot.Progress[^1] : null;
        var percent = string.Equals(snapshot.Status, "completed", StringComparison.Ordinal) ? 100 : (latestProgress?.Percent ?? 0);

        var rawWarnings = (conversion?.Build.Warnings ?? [])
            .Concat(conversion?.Warnings ?? [])
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var boundedWarnings = rawWarnings
            .Take(ScopedMcpInputGuard.MaxTextWarningsOrErrors)
            .Select(ScopedMcpInputGuard.RedactPaths)
            .ToArray();

        var rawErrors = (conversion?.Build.Errors ?? [])
            .Concat(snapshot.Error is null ? [] : new[] { snapshot.Error })
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var boundedErrors = rawErrors
            .Take(ScopedMcpInputGuard.MaxTextWarningsOrErrors)
            .Select(ScopedMcpInputGuard.RedactPaths)
            .ToArray();

        var response = new McpBuildStatusResponse(
            JobScopeId: binding.JobScopeId,
            FileScopeId: binding.FileScopeId,
            Status: snapshot.Status,
            OutcomeKind: snapshot.OutcomeKind ?? snapshot.Status,
            ProgressPercent: percent,
            CurrentStage: latestProgress?.Stage,
            TotalPlanned: totalPlanned,
            TotalCreated: totalCreated,
            TotalSkipped: totalSkipped,
            CommittedCounts: committed,
            OutputAvailable: conversion?.Build.Succeeded == true && !string.IsNullOrWhiteSpace(conversion.Build.OutputRvtPath),
            OutputFileExistsOnDisk: snapshot.OutputFileExistsOnDisk,
            Warnings: boundedWarnings,
            Errors: boundedErrors,
            WarningsTruncated: rawWarnings.Length > boundedWarnings.Length,
            ErrorsTruncated: rawErrors.Length > boundedErrors.Length);

        return Task.FromResult(new McpToolCallResponse(
            Ok: true,
            ToolName: Descriptor.Name,
            PayloadJson: JsonSerializer.Serialize(response, ReviteerJsonContext.Default.McpBuildStatusResponse),
            Truncated: response.WarningsTruncated || response.ErrorsTruncated));
    }
}

public sealed class BuildCancelMcpTool(
    McpScopeRegistry registry,
    ConversionJobs conversionJobs) : IScopedMcpTool
{
    public McpToolDescriptor Descriptor { get; } = new(
        Name: "reviteer.build.cancel",
        Description: "Idempotently cancel an authorized in-flight conversion build job.",
        IsMutation: true,
        RequiresUserApproval: false);

    public Task<McpToolCallResponse> ExecuteAsync(McpToolCallRequest request, CancellationToken cancellationToken)
    {
        var args = string.IsNullOrWhiteSpace(request.ArgumentsJson)
            ? throw new McpToolException("INVALID_ARGUMENT", "ArgumentsJson with jobScopeId is required.")
            : JsonSerializer.Deserialize<McpCancelBuildRequest>(request.ArgumentsJson, ScopedMcpInputGuard.WebInputOptions)
              ?? throw new McpToolException("INVALID_ARGUMENT", "ArgumentsJson is invalid.");

        var binding = registry.ResolveJobScope(args.JobScopeId);
        ConversionJobSnapshot snapshot;
        try
        {
            conversionJobs.Cancel(binding.InternalJobId);
            snapshot = conversionJobs.Poll(binding.InternalJobId);
        }
        catch (KeyNotFoundException)
        {
            throw new McpToolException("JOB_NOT_FOUND", $"Conversion job '{binding.JobScopeId}' is no longer retained.");
        }

        var response = new McpCancelBuildResponse(
            JobScopeId: binding.JobScopeId,
            Status: snapshot.Status,
            Cancelled: string.Equals(snapshot.Status, "cancelled", StringComparison.Ordinal) || string.Equals(snapshot.Status, "running", StringComparison.Ordinal));

        return Task.FromResult(new McpToolCallResponse(
            Ok: true,
            ToolName: Descriptor.Name,
            PayloadJson: JsonSerializer.Serialize(response, ReviteerJsonContext.Default.McpCancelBuildResponse)));
    }
}

public sealed class ReopenQaMcpTool(
    McpScopeRegistry registry,
    ConversionJobs conversionJobs,
    TrustedPathGuard pathGuard,
    IRevitIpcClient bridge,
    IRevitReadinessService readinessService) : IScopedMcpTool
{
    public McpToolDescriptor Descriptor { get; } = new(
        Name: "reviteer.qa.reopen",
        Description: "Reopen the saved RVT for an authorized job in Revit and reconcile reopened element counts against committed build counts.",
        IsMutation: false,
        RequiresUserApproval: false);

    public async Task<McpToolCallResponse> ExecuteAsync(McpToolCallRequest request, CancellationToken cancellationToken)
    {
        var args = string.IsNullOrWhiteSpace(request.ArgumentsJson)
            ? throw new McpToolException("INVALID_ARGUMENT", "ArgumentsJson with jobScopeId is required.")
            : JsonSerializer.Deserialize<McpReopenQaRequest>(request.ArgumentsJson, ScopedMcpInputGuard.WebInputOptions)
              ?? throw new McpToolException("INVALID_ARGUMENT", "ArgumentsJson is invalid.");

        var binding = registry.ResolveJobScope(args.JobScopeId);
        ConversionJobSnapshot snapshot;
        try
        {
            snapshot = conversionJobs.Poll(binding.InternalJobId);
        }
        catch (KeyNotFoundException)
        {
            throw new McpToolException("JOB_NOT_FOUND", $"Conversion job '{binding.JobScopeId}' is no longer retained.");
        }

        if (string.Equals(snapshot.Status, "running", StringComparison.Ordinal))
        {
            throw new McpToolException("JOB_STILL_RUNNING", "Wait for the build job to finish before running reopen QA.");
        }

        var (_, _, _, conversion, _, _, _, _) = snapshot;
        var outputPath = conversion?.Build.OutputRvtPath ?? binding.OutputPath;
        var validatedPath = pathGuard.Validate(outputPath, PipelineFileRole.Output);
        if (!File.Exists(validatedPath))
        {
            throw new McpToolException("OUTPUT_NOT_FOUND", "Saved RVT output for this job was not found on disk.");
        }

        var readiness = await readinessService.CheckAsync(cancellationToken).ConfigureAwait(false);
        if (!readiness.Connected || !readiness.SupportsOpenDocument)
        {
            throw new McpToolException(
                readiness.Connected ? "REVIT_NOT_READY" : "REVIT_NOT_CONNECTED",
                readiness.BlockingReasons.Count > 0 ? readiness.BlockingReasons[0] : "RevitBridge is not connected for reopen QA.");
        }

        OpenRevitDocumentResponse reopened;
        try
        {
            reopened = await bridge.SendCommandAsync(
                "openDocument",
                new OpenRevitDocumentRequest(validatedPath),
                ReviteerJsonContext.Default.OpenRevitDocumentRequest,
                ReviteerJsonContext.Default.OpenRevitDocumentResponse,
                cancellationToken).ConfigureAwait(false)
                ?? throw new McpToolException("REVIT_OPEN_FAILED", "RevitBridge returned an empty openDocument response.");
        }
        catch (Exception ex) when (RevitIpcFailureClassifier.IsUnavailableFailure(ex) || ex is TimeoutException || ex is IOException || ex is RevitIpcException)
        {
            throw new McpToolException("REVIT_NOT_CONNECTED", ScopedMcpInputGuard.RedactPaths(ex.Message));
        }

        var (checks, discrepancies) = Reconcile(conversion?.Build.Passes ?? [], reopened);
        var parityStatus = !reopened.Opened
            ? "not_opened"
            : discrepancies.Count == 0
                ? "matched"
                : "discrepancy";

        var response = new McpReopenQaResponse(
            JobScopeId: binding.JobScopeId,
            Opened: reopened.Opened,
            ParityStatus: parityStatus,
            ActiveViewName: reopened.ActiveViewName,
            Is3DView: reopened.Is3DView,
            VisibleWallCount: reopened.VisibleWallCount,
            VisibleElementCount: reopened.VisibleElementCount,
            TotalDoorCount: reopened.TotalDoorCount,
            TotalWindowCount: reopened.TotalWindowCount,
            TotalFloorCount: reopened.TotalFloorCount,
            TotalRoofCount: reopened.TotalRoofCount,
            TotalShaftOpeningCount: reopened.TotalShaftOpeningCount,
            TotalStairCount: reopened.TotalStairCount,
            TextNoteCount: reopened.TextNoteCount,
            LevelCount: reopened.Levels?.Count ?? 0,
            FloorPlanCount: reopened.FloorPlans?.Count ?? 0,
            SectionCount: reopened.Sections?.Count ?? 0,
            CountChecks: checks,
            Discrepancies: discrepancies.Take(ScopedMcpInputGuard.MaxTextWarningsOrErrors).ToArray(),
            Message: ScopedMcpInputGuard.RedactPaths(reopened.Message));

        return new McpToolCallResponse(
            Ok: true,
            ToolName: Descriptor.Name,
            PayloadJson: JsonSerializer.Serialize(response, ReviteerJsonContext.Default.McpReopenQaResponse));
    }

    private static (IReadOnlyList<McpReopenCountCheck> Checks, IReadOnlyList<string> Discrepancies) Reconcile(
        IReadOnlyList<RevitBuildPassSummary> passes,
        OpenRevitDocumentResponse reopened)
    {
        var checks = new List<McpReopenCountCheck>();
        var discrepancies = new List<string>();
        if (!reopened.Opened)
        {
            discrepancies.Add(string.IsNullOrWhiteSpace(reopened.Message)
                ? "RevitBridge did not open the saved RVT document."
                : ScopedMcpInputGuard.RedactPaths(reopened.Message));
            return (checks, discrepancies);
        }

        if (!reopened.Is3DView)
        {
            discrepancies.Add("Reopened document active view is not a 3D view.");
        }

        var byPass = passes.ToDictionary(p => p.PassName, p => p.CreatedCount, StringComparer.OrdinalIgnoreCase);

        void Compare(string category, string passName, int? reopenedCount, bool allowGreaterTemplateElements = false)
        {
            if (!reopenedCount.HasValue || !byPass.TryGetValue(passName, out var committed))
            {
                return;
            }

            var delta = reopenedCount.Value - committed;
            checks.Add(new McpReopenCountCheck(category, committed, reopenedCount.Value, delta));
            if (allowGreaterTemplateElements ? reopenedCount.Value < committed : delta != 0)
            {
                discrepancies.Add($"{category} count mismatch: committed {committed}, reopened {reopenedCount.Value}.");
            }
        }

        Compare("Walls", "Walls", reopened.VisibleWallCount);
        Compare("Floors", "Floors", reopened.TotalFloorCount);
        Compare("Roofs", "Roofs", reopened.TotalRoofCount);
        Compare("Shafts", "Shafts", reopened.TotalShaftOpeningCount);
        Compare("Stairs", "Stairs", reopened.TotalStairCount);
        Compare("TextNotes", "TextNotes", reopened.TextNoteCount);
        if (reopened.Levels is not null)
        {
            Compare("Levels", "Levels", reopened.Levels.Count, allowGreaterTemplateElements: true);
        }

        if ((reopened.TotalDoorCount.HasValue || reopened.TotalWindowCount.HasValue)
            && byPass.TryGetValue("Openings", out var committedOpenings))
        {
            var reopenedOpenings = (reopened.TotalDoorCount ?? 0) + (reopened.TotalWindowCount ?? 0);
            var delta = reopenedOpenings - committedOpenings;
            checks.Add(new McpReopenCountCheck("Openings", committedOpenings, reopenedOpenings, delta));
            if (delta != 0)
            {
                discrepancies.Add($"Openings count mismatch: committed {committedOpenings}, reopened {reopenedOpenings}.");
            }
        }

        return (checks, discrepancies);
    }
}
