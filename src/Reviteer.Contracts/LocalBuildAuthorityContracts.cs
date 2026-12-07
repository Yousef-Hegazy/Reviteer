namespace Reviteer.Contracts;

public sealed record LocalBuildReviewRequest(string IntentId);

public sealed record LocalBuildReview(
    string IntentId,
    long Revision,
    string Fingerprint,
    bool HasPartialContent,
    bool OutputExists,
    bool HasBuildApproval,
    bool OverwriteApproved,
    bool PartialExportApproved);

public sealed record LocalBuildApprovalRequest(
    string IntentId,
    long ExpectedRevision,
    string ExpectedFingerprint,
    bool OverwriteExisting);

public sealed record LocalPartialExportConsentRequest(
    string IntentId,
    long ExpectedRevision,
    string ExpectedFingerprint,
    bool AllowPartialExport);

public sealed record LocalBuildStartRequest(string IntentId, long ExpectedRevision, string ExpectedFingerprint);
public sealed record LocalBuildJobRequest(string IntentId, long ApprovedRevision, string ApprovedFingerprint);

public sealed record LocalBuildApprovalResult(
    string IntentId,
    long ApprovedRevision,
    string ApprovedFingerprint,
    bool OverwriteApproved,
    bool PartialExportApproved);

public sealed record LocalBuildStartResult(
    string IntentId,
    string JobId,
    string Status,
    long ApprovedRevision,
    string ApprovedFingerprint,
    bool Deduplicated);

public sealed record LocalBuildStatusResult(
    string JobId,
    string Status,
    string OutcomeKind,
    int ProgressPercent,
    string? CurrentStage,
    int TotalPlanned,
    int TotalCreated,
    int TotalSkipped,
    IReadOnlyList<McpPassCommittedCount> CommittedCounts,
    bool OutputAvailable,
    bool? OutputFileExistsOnDisk,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string> Errors,
    bool WarningsTruncated,
    bool ErrorsTruncated,
    IReadOnlyList<ConversionWarning>? WarningItems = null);

public sealed record LocalBuildCancelResult(string JobId, string Status, bool Cancelled);

public sealed record LocalMappingApplyRequest(
    string IntentId,
    long ExpectedRevision,
    string ExpectedFingerprint,
    IReadOnlyList<McpMappingProposalInput> Proposals);

public sealed record LocalMappingApplyResult(
    string IntentId,
    long PreviousRevision,
    long NewRevision,
    string NewFingerprint,
    int AppliedCount,
    int AffectedElementCount,
    bool Deduplicated,
    IReadOnlyList<string> Warnings);
