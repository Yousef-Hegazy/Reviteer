using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Reviteer.Contracts;
using Reviteer.Desktop.Features.ConversionPipeline;

namespace Reviteer.Desktop.Features.ScopedMcp;

/// <summary>
/// Local-only authority boundary for reviewed mapping changes and Revit jobs. Providers receive a
/// read-only MCP host; this service is called only through native local IPC actions.
/// </summary>
public sealed class LocalBuildAuthorityService(
    McpScopeRegistry registry,
    PreviewSession session,
    OverrideStore overrideStore,
    IEnumerable<IScopedMcpTool> tools)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly Dictionary<string, IScopedMcpTool> _tools = tools.ToDictionary(tool => tool.Descriptor.Name, StringComparer.Ordinal);

    public async Task<LocalBuildReview> GetReviewAsync(string intentId, CancellationToken cancellationToken = default)
    {
        var review = await CaptureCurrentAsync(intentId, expectedRevision: null, expectedFingerprint: null, cancellationToken).ConfigureAwait(false);
        var hasApproval = registry.TryGetBuildApproval(intentId, review.Revision, review.Fingerprint, out var approval);
        return new LocalBuildReview(
            intentId,
            review.Revision,
            review.Fingerprint,
            review.HasPartialContent,
            File.Exists(review.Request.OutputPath),
            hasApproval,
            approval?.OverwriteExisting ?? false,
            approval?.AllowPartialExport ?? false);
    }

    public async Task<LocalBuildApprovalResult> ApproveBuildAsync(
        LocalBuildApprovalRequest request,
        CancellationToken cancellationToken = default)
    {
        var review = await CaptureCurrentAsync(request.IntentId, request.ExpectedRevision, request.ExpectedFingerprint, cancellationToken).ConfigureAwait(false);
        if (File.Exists(review.Request.OutputPath) && !request.OverwriteExisting)
        {
            throw new McpToolException("OVERWRITE_APPROVAL_REQUIRED", "The reviewed output already exists. Approve overwrite explicitly or choose another output path.");
        }

        var approval = registry.IssueLocalBuildApproval(
            request.IntentId,
            review.Scope.FileScopeId,
            review.Revision,
            review.Fingerprint,
            request.OverwriteExisting);
        return ToApprovalResult(approval);
    }

    public async Task<LocalBuildApprovalResult> SetPartialExportConsentAsync(
        LocalPartialExportConsentRequest request,
        CancellationToken cancellationToken = default)
    {
        var review = await CaptureCurrentAsync(request.IntentId, request.ExpectedRevision, request.ExpectedFingerprint, cancellationToken).ConfigureAwait(false);
        if (request.AllowPartialExport && !review.HasPartialContent)
        {
            throw new McpToolException("PARTIAL_EXPORT_NOT_REQUIRED", "The current reviewed export has no unresolved or excluded content.");
        }

        var approval = registry.SetPartialExportConsent(
            request.IntentId,
            review.Scope.FileScopeId,
            review.Revision,
            review.Fingerprint,
            request.AllowPartialExport);
        return ToApprovalResult(approval);
    }

    public async Task<LocalBuildStartResult> StartApprovedBuildAsync(
        LocalBuildStartRequest request,
        CancellationToken cancellationToken = default)
    {
        var review = await CaptureCurrentAsync(request.IntentId, request.ExpectedRevision, request.ExpectedFingerprint, cancellationToken).ConfigureAwait(false);
        var approval = registry.GetBuildApproval(request.IntentId, review.Revision, review.Fingerprint);
        if (review.HasPartialContent && !approval.AllowPartialExport)
        {
            throw new McpToolException("PARTIAL_EXPORT_APPROVAL_REQUIRED", "Explicit partial-export consent is required for this reviewed revision.");
        }

        var startRequest = new McpStartBuildRequest(
            review.Scope.FileScopeId,
            review.Revision,
            review.Fingerprint,
            approval.ApprovalToken,
            OverwriteExisting: approval.OverwriteExisting,
            AllowPartialExport: approval.AllowPartialExport);
        var result = await InvokeToolAsync(
            "reviteer.build.start",
            startRequest,
            ReviteerJsonContext.Default.McpStartBuildResponse,
            cancellationToken).ConfigureAwait(false);

        return new LocalBuildStartResult(
            request.IntentId,
            result.JobScopeId,
            result.Status,
            result.ApprovedRevision,
            result.ApprovedFingerprint,
            result.Deduplicated);
    }

    public async Task<LocalMappingApplyResult> ApplyReviewedMappingsAsync(
        LocalMappingApplyRequest request,
        CancellationToken cancellationToken = default)
    {
        var review = await CaptureCurrentAsync(request.IntentId, request.ExpectedRevision, request.ExpectedFingerprint, cancellationToken).ConfigureAwait(false);
        if (request.Proposals is null || request.Proposals.Count == 0)
        {
            throw new McpToolException("INVALID_ARGUMENT", "At least one locally reviewed mapping proposal is required.");
        }

        var key = BuildMappingOperationId(request.IntentId, review.Revision, review.Fingerprint, request.Proposals);
        var applyRequest = new McpApplyMappingsRequest(
            review.Scope.FileScopeId,
            review.Revision,
            review.Fingerprint,
            request.Proposals,
            key);
        var result = await InvokeToolAsync(
            "reviteer.mapping.apply",
            applyRequest,
            ReviteerJsonContext.Default.McpApplyMappingsResponse,
            cancellationToken).ConfigureAwait(false);

        return new LocalMappingApplyResult(
            request.IntentId,
            result.PreviousRevision,
            result.NewRevision,
            result.NewFingerprint,
            result.AppliedCount,
            result.AffectedElementCount,
            result.Deduplicated,
            result.Warnings);
    }

    public async Task<LocalBuildStatusResult> GetBuildStatusAsync(
        LocalBuildJobRequest request,
        CancellationToken cancellationToken = default)
    {
        var accepted = GetAcceptedBuild(request);
        var status = await InvokeToolAsync(
            "reviteer.build.status",
            new McpBuildStatusRequest(accepted.JobScopeId),
            ReviteerJsonContext.Default.McpBuildStatusResponse,
            cancellationToken).ConfigureAwait(false);

        return new LocalBuildStatusResult(
            status.JobScopeId,
            status.Status,
            status.OutcomeKind,
            status.ProgressPercent,
            status.CurrentStage,
            status.TotalPlanned,
            status.TotalCreated,
            status.TotalSkipped,
            status.CommittedCounts,
            status.OutputAvailable,
            status.OutputFileExistsOnDisk,
            status.Warnings,
            status.Errors,
            status.WarningsTruncated,
            status.ErrorsTruncated,
            Reviteer.Desktop.Features.ConversionPipeline.ConversionWarningClassifier.ClassifyAll(status.Warnings));
    }

    public async Task<LocalBuildCancelResult> CancelBuildAsync(
        LocalBuildJobRequest request,
        CancellationToken cancellationToken = default)
    {
        var accepted = GetAcceptedBuild(request);
        var result = await InvokeToolAsync(
            "reviteer.build.cancel",
            new McpCancelBuildRequest(accepted.JobScopeId),
            ReviteerJsonContext.Default.McpCancelBuildResponse,
            cancellationToken).ConfigureAwait(false);
        return new LocalBuildCancelResult(result.JobScopeId, result.Status, result.Cancelled);
    }

    public async Task<McpReopenQaResponse> ReopenForQaAsync(
        LocalBuildJobRequest request,
        CancellationToken cancellationToken = default)
    {
        var accepted = GetAcceptedBuild(request);
        return await InvokeToolAsync(
            "reviteer.qa.reopen",
            new McpReopenQaRequest(accepted.JobScopeId),
            ReviteerJsonContext.Default.McpReopenQaResponse,
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<CurrentReview> CaptureCurrentAsync(
        string intentId,
        long? expectedRevision,
        string? expectedFingerprint,
        CancellationToken cancellationToken)
    {
        var validatedIntentId = ScopedMcpInputGuard.ValidateOpaqueId(intentId, "INVALID_INTENT", nameof(intentId));
        ConversionRequest request;
        ConversionPreview? preview;
        long revision;
        try
        {
            (request, preview, revision) = session.CaptureActive();
        }
        catch (InvalidOperationException)
        {
            throw new McpToolException("PREVIEW_NOT_VALIDATED", "Validate the current conversion before approving or starting a build.");
        }

        if (preview?.Fingerprint is null)
        {
            throw new McpToolException("PREVIEW_NOT_VALIDATED", "The current conversion preview is not ready for local approval.");
        }

        if ((expectedRevision.HasValue && expectedRevision.Value != revision)
            || (expectedFingerprint is not null && !string.Equals(expectedFingerprint, preview.Fingerprint, StringComparison.Ordinal)))
        {
            throw new McpToolException("REVALIDATION_REQUIRED", "The current preview changed after it was reviewed. Review the latest revision before continuing.");
        }

        var scope = registry.AuthorizeFileScope(request, validatedIntentId);
        var settings = await overrideStore.LoadAsync(request, cancellationToken).ConfigureAwait(false);
        return new CurrentReview(
            scope,
            request,
            preview,
            revision,
            preview.Fingerprint,
            BuildStartMcpTool.HasPartialContent(preview, settings));
    }

    private McpStartBuildResponse GetAcceptedBuild(LocalBuildJobRequest request)
    {
        if (!registry.TryGetAcceptedBuildForIntent(request.IntentId, request.ApprovedRevision, request.ApprovedFingerprint, out var accepted)
            || accepted is null)
        {
            throw new McpToolException("BUILD_NOT_ACCEPTED", "No Revit job was accepted for this intent and reviewed revision.");
        }

        return accepted;
    }

    private async Task<T> InvokeToolAsync<T>(
        string toolName,
        object arguments,
        System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> responseType,
        CancellationToken cancellationToken)
    {
        if (!_tools.TryGetValue(toolName, out var tool))
        {
            throw new InvalidOperationException($"Required local operation '{toolName}' is not registered.");
        }

        var response = await tool.ExecuteAsync(
            new McpToolCallRequest(toolName, JsonSerializer.Serialize(arguments, arguments.GetType(), JsonOptions)),
            cancellationToken).ConfigureAwait(false);
        if (!response.Ok)
        {
            throw new McpToolException(response.ErrorCode ?? "LOCAL_OPERATION_FAILED", response.ErrorMessage ?? "The local operation failed.");
        }

        return JsonSerializer.Deserialize(response.PayloadJson ?? "null", responseType)
            ?? throw new McpToolException("LOCAL_OPERATION_FAILED", "The local operation returned no result.");
    }

    private static string BuildMappingOperationId(
        string intentId,
        long revision,
        string fingerprint,
        IReadOnlyList<McpMappingProposalInput> proposals)
    {
        var canonical = proposals
            .OrderBy(proposal => proposal.CadLayer, StringComparer.Ordinal)
            .ThenBy(proposal => proposal.ElementId, StringComparer.Ordinal)
            .ThenBy(proposal => proposal.Category, StringComparer.Ordinal)
            .ThenBy(proposal => proposal.Family, StringComparer.Ordinal)
            .ToArray();
        var json = JsonSerializer.SerializeToUtf8Bytes(new { intentId, revision, fingerprint, proposals = canonical }, JsonOptions);
        return $"map_{Convert.ToHexString(SHA256.HashData(json)).ToLowerInvariant()}";
    }

    private static LocalBuildApprovalResult ToApprovalResult(BuildApprovalRecord approval) => new(
        approval.IntentId,
        approval.Revision,
        approval.Fingerprint,
        approval.OverwriteExisting,
        approval.AllowPartialExport);

    private sealed record CurrentReview(
        AuthorizedFileScope Scope,
        ConversionRequest Request,
        ConversionPreview Preview,
        long Revision,
        string Fingerprint,
        bool HasPartialContent);
}
