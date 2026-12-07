using System.Text.Json;
using Reviteer.Contracts;
using Reviteer.Desktop.Features.ConversionPipeline;

namespace Reviteer.Desktop.Features.ScopedMcp;

internal static class ActivePreviewScopeHelper
{
    public static (AuthorizedFileScope Scope, ConversionRequest ActiveRequest, ConversionPreview Preview, long Revision) CaptureValidated(
        McpScopeRegistry registry,
        PreviewSession session,
        string? fileScopeId,
        long? expectedRevision,
        string? expectedFingerprint)
    {
        var scope = registry.ResolveFileScope(fileScopeId);
        ConversionRequest activeRequest;
        ConversionPreview? preview;
        long generation;
        try
        {
            (activeRequest, preview, generation) = session.CaptureActive();
        }
        catch (InvalidOperationException)
        {
            throw new McpToolException("PREVIEW_NOT_VALIDATED", "Validate the project preview before calling preflight or build tools.");
        }

        if (preview is null || string.IsNullOrWhiteSpace(preview.Fingerprint))
        {
            throw new McpToolException("PREVIEW_NOT_VALIDATED", "Preview validation is incomplete.");
        }

        if (!McpScopeRegistry.MatchesActiveRequest(scope, activeRequest))
        {
            throw new McpToolException("WRONG_FILE_SCOPE", $"File scope '{scope.FileScopeId}' does not match the active reviewed project.");
        }

        if (expectedRevision.HasValue && expectedRevision.Value != generation)
        {
            throw new McpToolException("STALE_REVISION", $"Expected revision {expectedRevision.Value} does not match current revision {generation}.");
        }

        if (!string.IsNullOrWhiteSpace(expectedFingerprint)
            && !string.Equals(expectedFingerprint, preview.Fingerprint, StringComparison.Ordinal))
        {
            throw new McpToolException("REVALIDATION_REQUIRED", "Reviewed fingerprint is stale because inputs or overrides changed.");
        }

        return (scope, activeRequest, preview, generation);
    }
}

public sealed class PreflightGetMcpTool(
    McpScopeRegistry registry,
    PreviewSession session) : IScopedMcpTool
{
    public McpToolDescriptor Descriptor { get; } = new(
        Name: "reviteer.preflight.get",
        Description: "Get bounded preflight diagnostics, element counts, unknown layers, and region summary for an authorized file scope.",
        IsMutation: false,
        RequiresUserApproval: false);

    public Task<McpToolCallResponse> ExecuteAsync(McpToolCallRequest request, CancellationToken cancellationToken)
    {
        var args = string.IsNullOrWhiteSpace(request.ArgumentsJson)
            ? throw new McpToolException("INVALID_ARGUMENT", "ArgumentsJson with fileScopeId is required.")
            : JsonSerializer.Deserialize<McpPreflightRequest>(request.ArgumentsJson, ScopedMcpInputGuard.WebInputOptions)
              ?? throw new McpToolException("INVALID_ARGUMENT", "ArgumentsJson is invalid.");

        var (scope, _, preview, revision) = ActivePreviewScopeHelper.CaptureValidated(
            registry, session, args.FileScopeId, args.ExpectedRevision, expectedFingerprint: null);

        var maxItems = ScopedMcpInputGuard.ClampLimit(args.MaxItems);
        var offset = ScopedMcpInputGuard.ClampOffset(args.Offset);
        var snapshot = PreflightSnapshotBuilder.Build(preview, cancellationToken);

        IEnumerable<PreflightExceptionItemPayload> filtered = snapshot.Items;
        if (!string.IsNullOrWhiteSpace(args.SeverityFilter))
        {
            var sev = args.SeverityFilter.Trim();
            filtered = filtered.Where(i => string.Equals(i.Severity, sev, StringComparison.OrdinalIgnoreCase));
        }

        var filteredList = filtered.ToArray();
        var pagedItems = filteredList
            .Skip(offset)
            .Take(maxItems)
            .Select(i => new McpPreflightItemSummary(
                ElementId: i.ElementId,
                CadLayer: ScopedMcpInputGuard.SanitizeText(i.CadLayer, 128),
                Severity: i.Severity,
                ReasonCode: i.ReasonCode,
                SuggestedCategory: i.SuggestedCategory,
                SuggestedFamily: i.SuggestedFamily,
                LevelName: i.LevelName))
            .ToArray();

        var truncated = offset + pagedItems.Length < filteredList.Length;
        var summary = snapshot.BuildSummary;
        var counts = new McpBuildSummaryCounts(
            summary.Levels, summary.Walls, summary.Doors, summary.Windows, summary.Columns,
            summary.Floors, summary.Roofs, summary.Shafts, summary.Stairs, summary.Rooms,
            summary.TextNotes, summary.TotalElements, summary.BuildableGeometryCount, summary.MissingCategories);

        var unknownLayers = snapshot.UnknownLayers
            .Take(ScopedMcpInputGuard.MaxAllowedItems)
            .Select(u => new McpUnknownLayerSummary(ScopedMcpInputGuard.SanitizeText(u.CadLayer, 128), u.ElementCount, u.SuggestedCategory))
            .ToArray();

        var regions = snapshot.Regions
            .Take(ScopedMcpInputGuard.MaxAllowedItems)
            .Select(r => new McpRegionSummary(r.Id, r.ElementCount, r.ActiveCount, r.ExcludedCount, r.Status, r.ExclusionKind, r.Role, r.AssignedLevelName, r.AssignedElevationMm))
            .ToArray();

        var warnings = preview.Warnings
            .Take(ScopedMcpInputGuard.MaxTextWarningsOrErrors)
            .Select(ScopedMcpInputGuard.RedactPaths)
            .ToArray();

        var response = new McpPreflightResponse(
            FileScopeId: scope.FileScopeId,
            Revision: revision,
            Fingerprint: preview.Fingerprint!,
            ReadyCount: snapshot.ReadyCount,
            AmberCount: snapshot.AmberCount,
            RedCount: snapshot.RedCount,
            TextReviewCount: snapshot.TextReviewCount,
            PlannedCounts: counts,
            Items: pagedItems,
            UnknownLayers: unknownLayers,
            Regions: regions,
            TotalItems: filteredList.Length,
            ReturnedItems: pagedItems.Length,
            Truncated: truncated,
            Warnings: warnings);

        return Task.FromResult(new McpToolCallResponse(
            Ok: true,
            ToolName: Descriptor.Name,
            PayloadJson: JsonSerializer.Serialize(response, ReviteerJsonContext.Default.McpPreflightResponse),
            Truncated: truncated,
            TotalCount: filteredList.Length,
            ReturnedCount: pagedItems.Length));
    }
}

public sealed class MappingProposeMcpTool(
    McpScopeRegistry registry,
    PreviewSession session) : IScopedMcpTool
{
    public McpToolDescriptor Descriptor { get; } = new(
        Name: "reviteer.mapping.propose",
        Description: "Validate candidate CAD-to-Revit layer/element mapping proposals against the reviewed preview revision without mutating state.",
        IsMutation: false,
        RequiresUserApproval: false);

    public Task<McpToolCallResponse> ExecuteAsync(McpToolCallRequest request, CancellationToken cancellationToken)
    {
        var args = string.IsNullOrWhiteSpace(request.ArgumentsJson)
            ? throw new McpToolException("INVALID_ARGUMENT", "ArgumentsJson is required.")
            : JsonSerializer.Deserialize<McpProposeMappingsRequest>(request.ArgumentsJson, ScopedMcpInputGuard.WebInputOptions)
              ?? throw new McpToolException("INVALID_ARGUMENT", "ArgumentsJson is invalid.");

        var (scope, _, preview, revision) = ActivePreviewScopeHelper.CaptureValidated(
            registry, session, args.FileScopeId, args.ExpectedRevision, args.ExpectedFingerprint);

        var rawProposals = args.Proposals ?? [];
        if (rawProposals.Count == 0)
        {
            throw new McpToolException("INVALID_ARGUMENT", "At least one mapping proposal is required.");
        }

        var truncated = rawProposals.Count > ScopedMcpInputGuard.MaxProposalsPerCall;
        var bounded = rawProposals.Take(ScopedMcpInputGuard.MaxProposalsPerCall).ToArray();
        var validated = ValidateAgainstPreview(preview, bounded);

        var response = new McpProposeMappingsResponse(
            FileScopeId: scope.FileScopeId,
            Revision: revision,
            Fingerprint: preview.Fingerprint!,
            ProposalSetId: $"prop_{Guid.NewGuid():N}",
            Proposals: validated,
            ValidCount: validated.Count(v => v.IsValid),
            RejectedCount: validated.Count(v => !v.IsValid),
            Truncated: truncated);

        return Task.FromResult(new McpToolCallResponse(
            Ok: true,
            ToolName: Descriptor.Name,
            PayloadJson: JsonSerializer.Serialize(response, ReviteerJsonContext.Default.McpProposeMappingsResponse),
            Truncated: truncated,
            TotalCount: rawProposals.Count,
            ReturnedCount: validated.Length));
    }

    /// <summary>
    /// Fills fields that carry no decision so a model is not sent back for them (each resend is a paid round):
    /// non-geometry categories get their placeholder family, a missing level the first level, a missing or zero
    /// height the 3 m storey default. Geometry categories still need a real family.
    /// </summary>
    internal static McpMappingProposalInput WithDefaults(ConversionPreview preview, McpMappingProposalInput proposal)
    {
        var category = ScopedMcpInputGuard.CanonicalCategory(proposal.Category);
        var family = string.IsNullOrWhiteSpace(proposal.Family)
            ? category switch
            {
                "Rooms" => "Room",
                "TextNotes" => "Text Note",
                "HeightAnnotations" => "Height Annotation",
                "Ignore" => "Excluded",
                _ => proposal.Family
            }
            : proposal.Family;
        var level = string.IsNullOrWhiteSpace(proposal.LevelName)
            ? preview.SemanticModel.Levels.Select(item => item.Name).FirstOrDefault(name => !string.IsNullOrWhiteSpace(name)) ?? proposal.LevelName
            : proposal.LevelName;
        var height = double.IsFinite(proposal.HeightMm) && proposal.HeightMm > 0 ? proposal.HeightMm : 3000;
        var sill = double.IsFinite(proposal.SillMm) && proposal.SillMm >= 0 ? proposal.SillMm : 0;
        return proposal with { Category = category, Family = family!, LevelName = level!, HeightMm = height, SillMm = sill };
    }

    internal static McpValidatedMappingProposal[] ValidateAgainstPreview(
        ConversionPreview preview,
        IReadOnlyList<McpMappingProposalInput> proposals)
    {
        var result = new McpValidatedMappingProposal[proposals.Count];
        for (var i = 0; i < proposals.Count; i++)
        {
            var p = WithDefaults(preview, proposals[i]);
            var (schemaOk, schemaReason) = ScopedMcpInputGuard.ValidateProposalSchema(p);
            string? rejection = schemaReason;
            var affectedCount = 0;

            if (schemaOk)
            {
                if (!preview.SemanticModel.Levels.Any(l => string.Equals(l.Name, p.LevelName, StringComparison.OrdinalIgnoreCase)))
                {
                    rejection = $"Level '{ScopedMcpInputGuard.SanitizeText(p.LevelName, 64)}' does not exist in the current preview.";
                }
                else if (p.ApplyToLayer)
                {
                    affectedCount = preview.RawCadGraph.Entities.Count(e => string.Equals(e.Layer, p.CadLayer, StringComparison.OrdinalIgnoreCase));
                    if (affectedCount == 0)
                    {
                        rejection = $"CAD layer '{ScopedMcpInputGuard.SanitizeText(p.CadLayer, 64)}' was not found in the current preview.";
                    }
                }
                else
                {
                    var matches = preview.RawCadGraph.Entities.Any(e =>
                        string.Equals(e.Id, p.ElementId, StringComparison.Ordinal)
                        && string.Equals(e.Layer, p.CadLayer, StringComparison.OrdinalIgnoreCase));
                    if (!matches)
                    {
                        rejection = "ElementId and CadLayer do not match an entity in the current preview.";
                    }
                    else
                    {
                        affectedCount = 1;
                    }
                }
            }

            result[i] = new McpValidatedMappingProposal(
                ProposalId: $"p_{i + 1}",
                CadLayer: ScopedMcpInputGuard.SanitizeText(p.CadLayer, 128),
                ElementId: p.ApplyToLayer ? null : ScopedMcpInputGuard.SanitizeText(p.ElementId, 128),
                ApplyToLayer: p.ApplyToLayer,
                Category: ScopedMcpInputGuard.CanonicalCategory(ScopedMcpInputGuard.SanitizeText(p.Category, 64)),
                Family: ScopedMcpInputGuard.SanitizeText(p.Family, 128),
                LevelName: ScopedMcpInputGuard.SanitizeText(p.LevelName, 128),
                HeightMm: p.HeightMm,
                SillMm: p.SillMm,
                IsValid: rejection is null,
                RejectionReason: rejection,
                AffectedElementCount: affectedCount,
                Rationale: string.IsNullOrWhiteSpace(p.Rationale) ? null : ScopedMcpInputGuard.SanitizeText(p.Rationale, 240));
        }

        return result;
    }
}

public sealed class MappingApplyMcpTool(
    McpScopeRegistry registry,
    PreviewSession session,
    OverrideStore overrideStore) : IScopedMcpTool, IDisposable
{
    private readonly SemaphoreSlim _applyLock = new(1, 1);

    public McpToolDescriptor Descriptor { get; } = new(
        Name: "reviteer.mapping.apply",
        Description: "Idempotently apply validated mapping proposals to an authorized reviewed revision and revalidate preview.",
        IsMutation: true,
        RequiresUserApproval: false);

    public void Dispose() => _applyLock.Dispose();

    public async Task<McpToolCallResponse> ExecuteAsync(McpToolCallRequest request, CancellationToken cancellationToken)
    {
        var args = string.IsNullOrWhiteSpace(request.ArgumentsJson)
            ? throw new McpToolException("INVALID_ARGUMENT", "ArgumentsJson is required.")
            : JsonSerializer.Deserialize<McpApplyMappingsRequest>(request.ArgumentsJson, ScopedMcpInputGuard.WebInputOptions)
              ?? throw new McpToolException("INVALID_ARGUMENT", "ArgumentsJson is invalid.");

        var idempotencyKey = ScopedMcpInputGuard.ValidateOpaqueId(
            string.IsNullOrWhiteSpace(request.IdempotencyKey) ? args.IdempotencyKey : request.IdempotencyKey,
            "IDEMPOTENCY_KEY_REQUIRED",
            nameof(args.IdempotencyKey));

        var fileScope = registry.ResolveFileScope(args.FileScopeId);
        var proposals = args.Proposals ?? [];
        if (proposals.Count == 0 || proposals.Count > ScopedMcpInputGuard.MaxProposalsPerCall)
        {
            throw new McpToolException("INVALID_ARGUMENT", $"Proposals count must be between 1 and {ScopedMcpInputGuard.MaxProposalsPerCall}.");
        }

        await _applyLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (registry.TryGetApplyIdempotent(fileScope.FileScopeId, idempotencyKey, out var recorded) && recorded is not null)
            {
                if (recorded.ExpectedRevision == args.ExpectedRevision
                    && string.Equals(recorded.ExpectedFingerprint, args.ExpectedFingerprint, StringComparison.Ordinal)
                    && session.CurrentRevision == recorded.Response.NewRevision)
                {
                    var replay = recorded.Response with { Deduplicated = true };
                    return new McpToolCallResponse(
                        Ok: true,
                        ToolName: Descriptor.Name,
                        PayloadJson: JsonSerializer.Serialize(replay, ReviteerJsonContext.Default.McpApplyMappingsResponse));
                }

                throw new McpToolException("STALE_REVISION", "Idempotency key was already committed at an earlier revision.");
            }

            var (_, activeRequest, preview, generation) = ActivePreviewScopeHelper.CaptureValidated(
                registry, session, fileScope.FileScopeId, args.ExpectedRevision, args.ExpectedFingerprint);

            var validated = MappingProposeMcpTool.ValidateAgainstPreview(preview, proposals);
            var rejected = validated.FirstOrDefault(v => !v.IsValid);
            if (rejected is not null)
            {
                throw new McpToolException("INVALID_MAPPING_PROPOSAL", rejected.RejectionReason ?? "One or more mapping proposals failed validation.");
            }

            foreach (var item in proposals)
            {
                var targetId = item.ApplyToLayer
                    ? preview.RawCadGraph.Entities.First(e => string.Equals(e.Layer, item.CadLayer, StringComparison.OrdinalIgnoreCase)).Id
                    : item.ElementId!;
                var tier1 = new Tier1Override(
                    ElementId: targetId,
                    CadLayer: item.CadLayer,
                    ApplyToLayer: item.ApplyToLayer,
                    Category: ScopedMcpInputGuard.CanonicalCategory(item.Category),
                    Family: item.Family,
                    LevelName: item.LevelName,
                    HeightMm: item.HeightMm,
                    SillMm: item.SillMm);
                await overrideStore.SetTier1Async(activeRequest, tier1, cancellationToken).ConfigureAwait(false);
            }

            var updated = await session.ValidateIfCurrentAsync(activeRequest, generation, cancellationToken).ConfigureAwait(false);
            var newRevision = session.CurrentRevision;
            var newFingerprint = updated.Fingerprint ?? string.Empty;
            var boundedWarnings = updated.Warnings
                .Take(ScopedMcpInputGuard.MaxTextWarningsOrErrors)
                .Select(ScopedMcpInputGuard.RedactPaths)
                .ToArray();

            var response = new McpApplyMappingsResponse(
                FileScopeId: fileScope.FileScopeId,
                PreviousRevision: generation,
                NewRevision: newRevision,
                NewFingerprint: newFingerprint,
                AppliedCount: proposals.Count,
                AffectedElementCount: validated.Sum(v => v.AffectedElementCount),
                Deduplicated: false,
                Warnings: boundedWarnings);

            registry.RecordApplyIdempotent(fileScope.FileScopeId, idempotencyKey, args.ExpectedRevision, args.ExpectedFingerprint, response);

            return new McpToolCallResponse(
                Ok: true,
                ToolName: Descriptor.Name,
                PayloadJson: JsonSerializer.Serialize(response, ReviteerJsonContext.Default.McpApplyMappingsResponse));
        }
        finally
        {
            _applyLock.Release();
        }
    }
}
