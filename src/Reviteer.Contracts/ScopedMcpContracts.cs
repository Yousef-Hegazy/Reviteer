namespace Reviteer.Contracts;

public sealed record McpToolDescriptor(
    string Name,
    string Description,
    bool IsMutation,
    bool RequiresUserApproval);

public sealed record McpToolCallRequest(
    string ToolName,
    string? ArgumentsJson = null,
    string? IdempotencyKey = null);

public sealed record McpToolCallResponse(
    bool Ok,
    string ToolName,
    string? ErrorCode = null,
    string? ErrorMessage = null,
    string? PayloadJson = null,
    bool Truncated = false,
    int? TotalCount = null,
    int? ReturnedCount = null);

public sealed record McpRevitReadinessResult(
    bool Ready,
    bool Connected,
    string State,
    string? RevitVersion,
    string? BridgeVersion,
    string? ProtocolVersion,
    bool SupportsBuild,
    bool SupportsOpenDocument,
    IReadOnlyList<string> Capabilities,
    IReadOnlyList<string> BlockingReasons,
    string CheckedAtUtc);

public sealed record McpListStandardsRequest(
    int MaxItems = 25,
    int Offset = 0);

public sealed record McpStandardsProfileDescriptor(
    string ProfileId,
    string Name,
    string Category,
    string Version,
    bool IsReadOnlyPreset,
    string? CodeReference,
    int LayerRuleCount);

public sealed record McpListStandardsResponse(
    IReadOnlyList<McpStandardsProfileDescriptor> Profiles,
    int TotalCount,
    int ReturnedCount,
    bool Truncated);

public sealed record McpGetStandardsProfileRequest(
    string ProfileId,
    int MaxLayerRules = 50,
    int Offset = 0);

public sealed record McpStandardsLayerRule(
    string Category,
    IReadOnlyList<string> Layers);

public sealed record McpGetStandardsProfileResponse(
    string ProfileId,
    string Name,
    string Category,
    string Version,
    bool IsReadOnlyPreset,
    FirmProfileDefaults Defaults,
    ComplianceAdvisoryRules? ComplianceAdvisories,
    IReadOnlyList<McpStandardsLayerRule> LayerRules,
    string? FallbackFamily,
    int TotalLayerRules,
    int ReturnedLayerRules,
    bool Truncated);

public sealed record McpPreflightRequest(
    string FileScopeId,
    long? ExpectedRevision = null,
    int MaxItems = 50,
    int Offset = 0,
    string? SeverityFilter = null);

public sealed record McpBuildSummaryCounts(
    int Levels,
    int Walls,
    int Doors,
    int Windows,
    int Columns,
    int Floors,
    int Roofs,
    int Shafts,
    int Stairs,
    int Rooms,
    int TextNotes,
    int TotalElements,
    int BuildableGeometryCount,
    IReadOnlyList<string> MissingCategories);

public sealed record McpPreflightItemSummary(
    string ElementId,
    string CadLayer,
    string Severity,
    string ReasonCode,
    string SuggestedCategory,
    string SuggestedFamily,
    string LevelName);

public sealed record McpUnknownLayerSummary(
    string CadLayer,
    int ElementCount,
    string SuggestedCategory);

public sealed record McpRegionSummary(
    string RegionId,
    int ElementCount,
    int ActiveCount,
    int ExcludedCount,
    string Status,
    string ExclusionKind,
    string? Role,
    string? AssignedLevelName,
    double? AssignedElevationMm);

public sealed record McpPreflightResponse(
    string FileScopeId,
    long Revision,
    string Fingerprint,
    int ReadyCount,
    int AmberCount,
    int RedCount,
    int TextReviewCount,
    McpBuildSummaryCounts PlannedCounts,
    IReadOnlyList<McpPreflightItemSummary> Items,
    IReadOnlyList<McpUnknownLayerSummary> UnknownLayers,
    IReadOnlyList<McpRegionSummary> Regions,
    int TotalItems,
    int ReturnedItems,
    bool Truncated,
    IReadOnlyList<string> Warnings);

public sealed record McpMappingProposalInput(
    string CadLayer,
    string Category,
    string Family,
    string LevelName,
    string? ElementId = null,
    bool ApplyToLayer = true,
    double HeightMm = 3000,
    double SillMm = 0,
    string? Rationale = null);

public sealed record McpProposeMappingsRequest(
    string FileScopeId,
    long ExpectedRevision,
    string ExpectedFingerprint,
    IReadOnlyList<McpMappingProposalInput> Proposals);

public sealed record McpValidatedMappingProposal(
    string ProposalId,
    string CadLayer,
    string? ElementId,
    bool ApplyToLayer,
    string Category,
    string Family,
    string LevelName,
    double HeightMm,
    double SillMm,
    bool IsValid,
    string? RejectionReason,
    int AffectedElementCount,
    string? Rationale = null);

public sealed record McpProposeMappingsResponse(
    string FileScopeId,
    long Revision,
    string Fingerprint,
    string ProposalSetId,
    IReadOnlyList<McpValidatedMappingProposal> Proposals,
    int ValidCount,
    int RejectedCount,
    bool Truncated);

public sealed record McpApplyMappingsRequest(
    string FileScopeId,
    long ExpectedRevision,
    string ExpectedFingerprint,
    IReadOnlyList<McpMappingProposalInput> Proposals,
    string IdempotencyKey);

public sealed record McpApplyMappingsResponse(
    string FileScopeId,
    long PreviousRevision,
    long NewRevision,
    string NewFingerprint,
    int AppliedCount,
    int AffectedElementCount,
    bool Deduplicated,
    IReadOnlyList<string> Warnings);

public sealed record McpStartBuildRequest(
    string FileScopeId,
    long ExpectedRevision,
    string ExpectedFingerprint,
    string ApprovalToken,
    bool OverwriteExisting = false,
    bool AllowPartialExport = false,
    string? IdempotencyKey = null);

public sealed record McpPassCommittedCount(
    string PassName,
    int PlannedCount,
    int CreatedCount,
    int SkippedCount);

public sealed record McpStartBuildResponse(
    string JobScopeId,
    string FileScopeId,
    long ApprovedRevision,
    string ApprovedFingerprint,
    string Status,
    bool Deduplicated);

public sealed record McpBuildStatusRequest(string JobScopeId);

public sealed record McpBuildStatusResponse(
    string JobScopeId,
    string FileScopeId,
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
    bool ErrorsTruncated);

public sealed record McpCancelBuildRequest(string JobScopeId);

public sealed record McpCancelBuildResponse(
    string JobScopeId,
    string Status,
    bool Cancelled);

public sealed record McpReopenQaRequest(string JobScopeId);

public sealed record McpReopenCountCheck(
    string Category,
    int CommittedCount,
    int ReopenedCount,
    int Delta);

public sealed record McpReopenLevelEvidence(string Name, double ElevationMm);

public sealed record McpReopenQaResponse(
    string JobScopeId,
    bool Opened,
    string ParityStatus,
    string? ActiveViewName,
    bool Is3DView,
    int? VisibleWallCount,
    int? VisibleElementCount,
    int? TotalDoorCount,
    int? TotalWindowCount,
    int? TotalFloorCount,
    int? TotalRoofCount,
    int? TotalShaftOpeningCount,
    int? TotalStairCount,
    int? TextNoteCount,
    int LevelCount,
    int FloorPlanCount,
    int SectionCount,
    IReadOnlyList<McpReopenCountCheck> CountChecks,
    IReadOnlyList<string> Discrepancies,
    string? Message,
    IReadOnlyList<McpReopenLevelEvidence>? ReopenedLevels = null);

public sealed record McpLayersRequest(
    string FileScopeId,
    long? ExpectedRevision = null,
    int MaxItems = 50,
    int Offset = 0);

public sealed record McpLayerTextSample(string Text, double? TextHeightMm, double X, double Y);

/// <summary>Raw per-layer drawing facts (never the DWG itself): entity mix, sample texts, blocks, extent and wall-pair spacing.</summary>
public sealed record McpLayerSummary(
    string Layer,
    int EntityCount,
    IReadOnlyDictionary<string, int> EntityTypes,
    IReadOnlyList<McpLayerTextSample> SampleTexts,
    IReadOnlyList<string> BlockNames,
    IReadOnlyList<double> BoundsMm,
    int ParallelPairs,
    double? MedianPairSpacingMm,
    string? ContentHint);

public sealed record McpLayersResponse(
    string FileScopeId,
    long Revision,
    IReadOnlyList<McpLayerSummary> Layers,
    int TotalLayers,
    bool Truncated);

public sealed record McpLayerSampleRequest(
    string FileScopeId,
    string Layer,
    string Kind = "text",
    int N = 8,
    long? ExpectedRevision = null);

public sealed record McpLayerSampleResponse(
    string FileScopeId,
    long Revision,
    string Layer,
    string Kind,
    IReadOnlyList<string> Items,
    int Total);

/// <summary>
/// One request shape for every read-only <c>reviteer.drawing.*</c> tool. Unused fields are ignored.
/// Parsed drawing content (never the DWG binary) is shared only with explicit consent (NFR-14).
/// </summary>
public sealed record McpDrawingQueryRequest(
    string FileScopeId,
    long? ExpectedRevision = null,
    string? Layer = null,
    string? Kind = null,
    string? Pattern = null,
    IReadOnlyList<double>? BboxMm = null,
    double? X = null,
    double? Y = null,
    double? RadiusMm = null,
    int Page = 0,
    int PageSize = 0);

/// <summary>Paged, byte-capped (about 8 KB) result of a <c>reviteer.drawing.*</c> tool.</summary>
public sealed record McpDrawingQueryResponse(
    string FileScopeId,
    long Revision,
    string Query,
    IReadOnlyList<string> Items,
    int Total,
    int Page,
    bool HasMore);
