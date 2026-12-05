using Reviteer.Contracts;

namespace Reviteer.Desktop.Features.ScopedMcp;

public sealed partial class McpScopeRegistry
{
    private readonly Dictionary<string, BuildApprovalRecord> _approvals = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _approvalByReview = new(StringComparer.Ordinal);
    private readonly Dictionary<string, McpStartBuildResponse> _acceptedBuilds = new(StringComparer.Ordinal);

    /// <summary>
    /// Compatibility guard for older guided handlers. Provider sharing and answers cannot mint local
    /// build authority; use LocalBuildAuthorityService after an explicit local action.
    /// </summary>
    public BuildApprovalRecord GrantBuildApproval(
        string fileScopeId,
        long revision,
        string fingerprint,
        bool allowPartialExport = false)
    {
        _ = ResolveFileScope(fileScopeId);
        throw new McpToolException("LOCAL_APPROVAL_REQUIRED", "Build authority is issued only by an explicit local approval action.");
    }

    internal BuildApprovalRecord IssueLocalBuildApproval(
        string intentId,
        string fileScopeId,
        long revision,
        string fingerprint,
        bool overwriteExisting)
    {
        var scope = ResolveFileScope(fileScopeId);
        var validatedIntentId = ScopedMcpInputGuard.ValidateOpaqueId(intentId, "INVALID_INTENT", nameof(intentId));
        ArgumentException.ThrowIfNullOrWhiteSpace(fingerprint);
        if (!string.Equals(scope.IntentId, validatedIntentId, StringComparison.Ordinal))
        {
            throw new McpToolException("INTENT_SCOPE_MISMATCH", "Build approval intent does not match the authorized file scope.");
        }

        var reviewKey = BuildReviewKey(fileScopeId, revision, fingerprint);
        var token = $"appr_{Guid.NewGuid():N}";
        var record = new BuildApprovalRecord(
            ApprovalToken: token,
            FileScopeId: scope.FileScopeId,
            IntentId: validatedIntentId,
            Revision: revision,
            Fingerprint: fingerprint,
            OverwriteExisting: overwriteExisting,
            AllowPartialExport: false,
            ApprovedAtUtc: DateTimeOffset.UtcNow);

        lock (_gate)
        {
            if (_approvalByReview.TryGetValue(reviewKey, out var previousToken))
            {
                _approvals.Remove(previousToken);
            }
            _approvals[token] = record;
            _approvalByReview[reviewKey] = token;
        }

        return record;
    }

    internal BuildApprovalRecord SetPartialExportConsent(
        string intentId,
        string fileScopeId,
        long revision,
        string fingerprint,
        bool allowPartialExport)
    {
        var validatedIntentId = ScopedMcpInputGuard.ValidateOpaqueId(intentId, "INVALID_INTENT", nameof(intentId));
        var reviewKey = BuildReviewKey(fileScopeId, revision, fingerprint);
        lock (_gate)
        {
            if (!_approvalByReview.TryGetValue(reviewKey, out var token)
                || !_approvals.TryGetValue(token, out var approval)
                || !string.Equals(approval.IntentId, validatedIntentId, StringComparison.Ordinal))
            {
                throw new McpToolException("APPROVAL_REQUIRED", "Approve the current build before changing partial-export consent.");
            }

            if (approval.Consumed)
            {
                throw new McpToolException("APPROVAL_CONSUMED", "This approval already started its accepted Revit job.");
            }

            var updated = approval with { AllowPartialExport = allowPartialExport };
            _approvals[token] = updated;
            return updated;
        }
    }

    internal BuildApprovalRecord GetBuildApproval(string intentId, long revision, string fingerprint)
    {
        var scope = ResolveIntentScope(intentId);
        var reviewKey = BuildReviewKey(scope.FileScopeId, revision, fingerprint);
        lock (_gate)
        {
            if (_approvalByReview.TryGetValue(reviewKey, out var token)
                && _approvals.TryGetValue(token, out var approval)
                && string.Equals(approval.IntentId, scope.IntentId, StringComparison.Ordinal))
            {
                return approval;
            }
        }

        throw new McpToolException("APPROVAL_REQUIRED", "Explicit current-revision build approval is required.");
    }

    internal bool TryGetBuildApproval(string intentId, long revision, string fingerprint, out BuildApprovalRecord? approval)
    {
        var scope = ResolveIntentScope(intentId);
        var reviewKey = BuildReviewKey(scope.FileScopeId, revision, fingerprint);
        lock (_gate)
        {
            if (_approvalByReview.TryGetValue(reviewKey, out var token)
                && _approvals.TryGetValue(token, out approval)
                && !approval.Consumed
                && string.Equals(approval.IntentId, scope.IntentId, StringComparison.Ordinal))
            {
                return true;
            }
        }

        approval = null;
        return false;
    }

    public BuildApprovalRecord ValidateBuildApproval(
        string fileScopeId,
        long currentRevision,
        string currentFingerprint,
        string? approvalToken,
        bool requiresPartialExportConsent,
        bool overwriteExisting,
        bool allowPartialExport)
    {
        var validatedToken = ScopedMcpInputGuard.ValidateOpaqueId(approvalToken, "APPROVAL_REQUIRED", nameof(approvalToken));
        lock (_gate)
        {
            if (!_approvals.TryGetValue(validatedToken, out var approval)
                || !string.Equals(approval.FileScopeId, fileScopeId, StringComparison.Ordinal))
            {
                throw new McpToolException("APPROVAL_REQUIRED", "Explicit user build approval is required for this file scope.");
            }

            if (approval.Revision != currentRevision
                || !string.Equals(approval.Fingerprint, currentFingerprint, StringComparison.Ordinal))
            {
                throw new McpToolException("REVALIDATION_REQUIRED", "Build approval is stale because the reviewed revision or settings changed.");
            }

            if (approval.OverwriteExisting != overwriteExisting || approval.AllowPartialExport != allowPartialExport)
            {
                throw new McpToolException("APPROVAL_SCOPE_MISMATCH", "Build options differ from the locally approved output scope.");
            }

            if (approval.Consumed)
            {
                throw new McpToolException("APPROVAL_CONSUMED", "This approval already started its accepted Revit job.");
            }

            if (requiresPartialExportConsent && !approval.AllowPartialExport)
            {
                throw new McpToolException("PARTIAL_EXPORT_APPROVAL_REQUIRED", "Explicit partial-export approval is required for unresolved items or exclusions.");
            }

            return approval;
        }
    }

    public BuildApprovalRecord ValidateBuildApproval(
        string fileScopeId,
        long currentRevision,
        string currentFingerprint,
        string? approvalToken,
        bool requiresPartialExportConsent)
    {
        var validatedToken = ScopedMcpInputGuard.ValidateOpaqueId(approvalToken, "APPROVAL_REQUIRED", nameof(approvalToken));
        BuildApprovalRecord approval;
        lock (_gate)
        {
            if (!_approvals.TryGetValue(validatedToken, out var found)
                || !string.Equals(found.FileScopeId, fileScopeId, StringComparison.Ordinal))
            {
                throw new McpToolException("APPROVAL_REQUIRED", "Explicit user build approval is required for this file scope.");
            }

            approval = found;
        }

        return ValidateBuildApproval(
            fileScopeId,
            currentRevision,
            currentFingerprint,
            validatedToken,
            requiresPartialExportConsent,
            approval.OverwriteExisting,
            approval.AllowPartialExport);
    }

    public bool TryGetAcceptedBuild(string fileScopeId, long revision, string fingerprint, out McpStartBuildResponse? response)
    {
        lock (_gate)
        {
            return _acceptedBuilds.TryGetValue(BuildReviewKey(fileScopeId, revision, fingerprint), out response);
        }
    }

    internal bool TryGetAcceptedBuildForIntent(string intentId, long revision, string fingerprint, out McpStartBuildResponse? response)
    {
        var scope = ResolveIntentScope(intentId);
        return TryGetAcceptedBuild(scope.FileScopeId, revision, fingerprint, out response);
    }

    internal McpStartBuildResponse StartOrGetAcceptedBuild(
        string fileScopeId,
        long revision,
        string fingerprint,
        string outputPath,
        string approvalToken,
        Func<string> startJob)
    {
        ArgumentNullException.ThrowIfNull(startJob);
        var key = BuildReviewKey(fileScopeId, revision, fingerprint);
        lock (_gate)
        {
            if (_acceptedBuilds.TryGetValue(key, out var existing))
            {
                return existing with { Deduplicated = true };
            }

            var internalJobId = startJob();
            var jobScopeId = $"job_{Guid.NewGuid():N}";
            _jobScopes[jobScopeId] = new AuthorizedJobBinding(jobScopeId, fileScopeId, internalJobId, outputPath);
            var response = new McpStartBuildResponse(
                JobScopeId: jobScopeId,
                FileScopeId: fileScopeId,
                ApprovedRevision: revision,
                ApprovedFingerprint: fingerprint,
                Status: "running",
                Deduplicated: false);
            _acceptedBuilds[key] = response;
            if (_approvals.TryGetValue(approvalToken, out var approval))
            {
                _approvals[approvalToken] = approval with { Consumed = true };
            }
            return response;
        }
    }

    private static string BuildReviewKey(string fileScopeId, long revision, string fingerprint) =>
        $"{fileScopeId}:{revision}:{fingerprint}";
}
