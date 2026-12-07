using System.Text.Json.Serialization;

namespace Reviteer.Contracts;

/// <summary>
/// Envelope for incoming Photino IPC requests from the frontend.
/// </summary>
public sealed record IpcRequestEnvelope(
    string Id,
    string Method,
    string? PayloadJson = null);

/// <summary>
/// Envelope for outgoing Photino IPC responses to the frontend.
/// </summary>
public sealed record IpcResponseEnvelope(
    string Id,
    bool Ok,
    string? PayloadJson = null,
    string? Error = null);

/// <summary>
/// Request payload for the health ping IPC method.
/// </summary>
public sealed record PingPayload(string? ClientTimestamp = null);

/// <summary>
/// Response payload for the health ping IPC method.
/// </summary>
public sealed record PongResponse(
    string Status,
    string ServerTimestampUtc,
    string Version,
    string? ProtocolVersion = null,
    string? RevitVersion = null,
    IReadOnlyList<string>? Capabilities = null);

[JsonConverter(typeof(JsonStringEnumConverter<BuildOutcome>))]
public enum BuildOutcome { Usable, Partial, Failed }

public sealed record DocumentGenerationOptions(
    bool GenerateFloorPlans,
    bool GenerateElevations,
    bool GenerateSchedules,
    bool GenerateAnnotations,
    bool GenerateRoofPlan = true,
    int GenerateSections = 2,
    bool GenerateSheets = false,
    string? SheetTitleblock = null,
    IReadOnlyList<string>? ScheduleCategories = null);
public sealed record BuildRevitModelRequest(SemanticBuildingModel Model, string? TemplatePath, string OutputRvtPath, string? JobId = null, DocumentGenerationOptions? DocumentOptions = null, bool OverwriteExisting = false);
public sealed record RevitBuildPassProgress(string PassName, int PassIndex, int TotalPasses, string Status);
public sealed record RevitBuildPassSummary(string PassName, int CreatedCount, long ElapsedMs, IReadOnlyList<string> Warnings, IReadOnlyList<string> Errors, int PlannedCount = 0, int SkippedCount = 0);
public sealed record RevitBuildElementEvidence(string ModelId, string Category, string? LevelId, IReadOnlyList<string> SourceIds,
    string? SourceLayer, string? SelectedFamilyOrType, long? CreatedElementId, string? ActualFamily, string? ActualType, bool? VerifiedInSavedModel = null);
/// <summary>Structured conversion warning: a stable machine code plus the host's English message and subject (layer, id, ...).</summary>
public sealed record ConversionWarning(string Code, string Message, string? Subject = null);

public sealed record BuildRevitModelResponse(bool Succeeded, string? OutputRvtPath, IReadOnlyList<RevitBuildPassSummary> Passes, IReadOnlyList<string> Warnings, IReadOnlyList<string> Errors, long ElapsedMs, BuildOutcome Outcome = BuildOutcome.Failed, IReadOnlyList<RevitBuildElementEvidence>? ElementEvidence = null);
public sealed record OpenRevitDocumentRequest(
    string Path,
    IReadOnlyList<CoordinateControlPoint>? ControlPoints = null);
public sealed record DocumentViewBoundsMm(double MinX, double MinY, double MaxX, double MaxY);
public sealed record ReopenedTextNoteInfo(
    string Text,
    string OwnerViewName,
    string? OwnerLevelName,
    double PositionXMm,
    double PositionYMm,
    double RotationDeg);
public sealed record ReopenedOpeningInfo(
    string Kind,
    string FamilyName,
    string TypeName,
    string LevelName,
    long HostWallId,
    double WidthMm,
    double HeightMm,
    double SillHeightMm,
    double PositionXMm,
    double PositionYMm,
    bool HandFlipped,
    bool FacingFlipped);
public sealed record ReopenedFloorPlanInfo(
    string ViewName,
    string LevelName,
    double ElevationMm,
    int VisibleWallCount,
    int VisibleElementCount,
    int TextNoteCount,
    DocumentViewBoundsMm? VisibleBoundsMm = null,
    IReadOnlyList<ReopenedTextNoteInfo>? TextNotes = null,
    int VisibleDoorCount = 0,
    int VisibleWindowCount = 0,
    int VisibleStairCount = 0,
    int VisibleCadUnderlayCount = 0,
    string? DetailLevel = null,
    string? DisplayStyle = null);
public sealed record ReopenedLevelInfo(
    long ElementId,
    string Name,
    double ElevationMm);
public sealed record ReopenedFloorInfo(
    long ElementId,
    string LevelName,
    double ElevationMm,
    double HeightOffsetMm,
    double ThicknessMm,
    int BoundaryLoopCount,
    bool HasInnerLoops);
public sealed record ReopenedRoofInfo(
    long ElementId,
    string LevelName,
    double ElevationMm,
    double HeightOffsetMm,
    double ThicknessMm,
    double SlopePercent);
public sealed record ReopenedShaftOpeningInfo(
    long ElementId,
    string BaseLevelName,
    string? TopLevelName,
    double BaseOffsetMm,
    double TopOffsetMm);
public sealed record ReopenedStairInfo(
    long ElementId,
    string TypeName,
    string BaseLevelName,
    string? TopLevelName,
    int ActualRiserCount,
    double ActualRiserHeightMm,
    double ActualTreadDepthMm,
    int RunCount,
    int LandingCount,
    string? MaterialName = null);
public sealed record ReopenedSectionInfo(
    string ViewName,
    int VisibleWallCount,
    int VisibleStairCount,
    int VisibleElementCount,
    DocumentViewBoundsMm? VisibleBoundsMm = null,
    string? DetailLevel = null,
    string? DisplayStyle = null);
public sealed record OpenRevitDocumentResponse(
    bool Opened,
    string? Message = null,
    string? ActiveViewName = null,
    bool Is3DView = false,
    int? VisibleWallCount = null,
    int? VisibleElementCount = null,
    DocumentViewBoundsMm? VisibleBoundsMm = null,
    int? TextNoteCount = null,
    Point3? SharedOriginMm = null,
    double? TrueNorthAngleDeg = null,
    Point3? ProjectBasePointMm = null,
    Point3? SurveyPointMm = null,
    IReadOnlyList<ControlPointVerificationResult>? ControlPointResults = null,
    IReadOnlyList<ReopenedFloorPlanInfo>? FloorPlans = null,
    int? TotalDoorCount = null,
    int? TotalWindowCount = null,
    IReadOnlyList<ReopenedOpeningInfo>? Openings = null,
    int? TotalFloorCount = null,
    int? TotalRoofCount = null,
    int? TotalShaftOpeningCount = null,
    IReadOnlyList<ReopenedLevelInfo>? Levels = null,
    IReadOnlyList<ReopenedFloorInfo>? Floors = null,
    IReadOnlyList<ReopenedRoofInfo>? Roofs = null,
    IReadOnlyList<ReopenedShaftOpeningInfo>? ShaftOpenings = null,
    int? TotalStairCount = null,
    int? CadUnderlayCount = null,
    IReadOnlyList<ReopenedStairInfo>? Stairs = null,
    IReadOnlyList<ReopenedSectionInfo>? Sections = null,
    int? ActiveViewStairCount = null,
    string? ActiveViewDetailLevel = null,
    string? ActiveViewDisplayStyle = null);

public sealed record EnvironmentHealthStatus(bool AutoCad, bool Oda, bool Winget);
public sealed record EnvironmentInstallSnapshot(string Status, IReadOnlyList<string> Progress, EnvironmentHealthStatus? Health);

/// <summary>
/// Compile-time System.Text.Json source generation context for Reviteer contracts.
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(RawCadGraph))]
[JsonSerializable(typeof(SemanticBuildingModel))]
[JsonSerializable(typeof(FirmProfile))]
[JsonSerializable(typeof(IpcRequestEnvelope))]
[JsonSerializable(typeof(IpcResponseEnvelope))]
[JsonSerializable(typeof(PingPayload))]
[JsonSerializable(typeof(PongResponse))]
[JsonSerializable(typeof(EnvironmentHealthStatus))]
[JsonSerializable(typeof(EnvironmentInstallSnapshot))]
[JsonSerializable(typeof(BuildRevitModelRequest))]
[JsonSerializable(typeof(BuildRevitModelResponse))]
[JsonSerializable(typeof(OpenRevitDocumentRequest))]
[JsonSerializable(typeof(DocumentViewBoundsMm))]
[JsonSerializable(typeof(ReopenedTextNoteInfo))]
[JsonSerializable(typeof(ReopenedFloorPlanInfo))]
[JsonSerializable(typeof(OpenRevitDocumentResponse))]
[JsonSerializable(typeof(RevitBuildPassProgress))]
[JsonSerializable(typeof(ComplianceAdvisory))]
[JsonSerializable(typeof(ComplianceAdvisoryReport))]
[JsonSerializable(typeof(ViewportCadEntity))]
[JsonSerializable(typeof(ViewportCadBlock))]
[JsonSerializable(typeof(ViewportCadGraph))]
[JsonSerializable(typeof(ViewportWallElement))]
[JsonSerializable(typeof(ViewportOpeningElement))]
[JsonSerializable(typeof(ViewportFloorSlab))]
[JsonSerializable(typeof(ViewportRoofElement))]
[JsonSerializable(typeof(ViewportShaftOpeningElement))]
[JsonSerializable(typeof(ReopenedLevelInfo))]
[JsonSerializable(typeof(ReopenedFloorInfo))]
[JsonSerializable(typeof(ReopenedRoofInfo))]
[JsonSerializable(typeof(ReopenedShaftOpeningInfo))]
[JsonSerializable(typeof(ReopenedStairInfo))]
[JsonSerializable(typeof(ReopenedSectionInfo))]
[JsonSerializable(typeof(ViewportRoomElement))]
[JsonSerializable(typeof(ViewportTextLabel))]
[JsonSerializable(typeof(TextNoteElement))]
[JsonSerializable(typeof(CadTextDisposition))]
[JsonSerializable(typeof(TextHorizontalJustification))]
[JsonSerializable(typeof(TextVerticalJustification))]
[JsonSerializable(typeof(ViewportColumnElement))]
[JsonSerializable(typeof(ViewportSemanticModel))]
[JsonSerializable(typeof(ViewportPreviewResponse))]
[JsonSerializable(typeof(GetConversionPreviewRequest))]
[JsonSerializable(typeof(GetConversionPreviewChunkRequest))]
[JsonSerializable(typeof(CancelConversionPreviewRequest))]
[JsonSerializable(typeof(ViewportPreviewChunkResponse))]
[JsonSerializable(typeof(CadFileRole))]
[JsonSerializable(typeof(CadRegionRoleConfidence))]
[JsonSerializable(typeof(CadRegionSummary))]
[JsonSerializable(typeof(CadUnitResolutionStatus))]
[JsonSerializable(typeof(CadAlignmentStatus))]
[JsonSerializable(typeof(CadTransformSpec))]
[JsonSerializable(typeof(KnownDistanceCheck))]
[JsonSerializable(typeof(CadFileCoordinationOverride))]
[JsonSerializable(typeof(CadXrefDiagnostic))]
[JsonSerializable(typeof(CadFileCoordinationSummary))]
[JsonSerializable(typeof(CadCoordinationDecision))]
[JsonSerializable(typeof(InspectCadCoordinationRequest))]
[JsonSerializable(typeof(CoordinateControlPoint))]
[JsonSerializable(typeof(ControlPointVerificationResult))]
[JsonSerializable(typeof(McpToolDescriptor))]
[JsonSerializable(typeof(McpToolCallRequest))]
[JsonSerializable(typeof(McpToolCallResponse))]
[JsonSerializable(typeof(McpRevitReadinessResult))]
[JsonSerializable(typeof(McpListStandardsRequest))]
[JsonSerializable(typeof(McpStandardsProfileDescriptor))]
[JsonSerializable(typeof(McpListStandardsResponse))]
[JsonSerializable(typeof(McpGetStandardsProfileRequest))]
[JsonSerializable(typeof(McpStandardsLayerRule))]
[JsonSerializable(typeof(McpGetStandardsProfileResponse))]
[JsonSerializable(typeof(McpPreflightRequest))]
[JsonSerializable(typeof(McpLayersRequest))]
[JsonSerializable(typeof(McpLayerTextSample))]
[JsonSerializable(typeof(McpLayerSummary))]
[JsonSerializable(typeof(McpLayersResponse))]
[JsonSerializable(typeof(McpLayerSampleRequest))]
[JsonSerializable(typeof(McpLayerSampleResponse))]
[JsonSerializable(typeof(McpDrawingQueryRequest))]
[JsonSerializable(typeof(McpDrawingQueryResponse))]
[JsonSerializable(typeof(McpBuildSummaryCounts))]
[JsonSerializable(typeof(McpPreflightItemSummary))]
[JsonSerializable(typeof(McpUnknownLayerSummary))]
[JsonSerializable(typeof(McpRegionSummary))]
[JsonSerializable(typeof(McpPreflightResponse))]
[JsonSerializable(typeof(McpMappingProposalInput))]
[JsonSerializable(typeof(McpProposeMappingsRequest))]
[JsonSerializable(typeof(McpValidatedMappingProposal))]
[JsonSerializable(typeof(McpProposeMappingsResponse))]
[JsonSerializable(typeof(McpApplyMappingsRequest))]
[JsonSerializable(typeof(McpApplyMappingsResponse))]
[JsonSerializable(typeof(McpStartBuildRequest))]
[JsonSerializable(typeof(McpPassCommittedCount))]
[JsonSerializable(typeof(McpStartBuildResponse))]
[JsonSerializable(typeof(McpBuildStatusRequest))]
[JsonSerializable(typeof(McpBuildStatusResponse))]
[JsonSerializable(typeof(McpCancelBuildRequest))]
[JsonSerializable(typeof(McpCancelBuildResponse))]
[JsonSerializable(typeof(McpReopenQaRequest))]
[JsonSerializable(typeof(McpReopenCountCheck))]
[JsonSerializable(typeof(McpReopenQaResponse))]
[JsonSerializable(typeof(AiProviderKind))]
[JsonSerializable(typeof(CredentialCustodyMode))]
[JsonSerializable(typeof(AiMessageRole))]
[JsonSerializable(typeof(AiResponseFormatKind))]
[JsonSerializable(typeof(AiProviderErrorCode))]
[JsonSerializable(typeof(AiModelDescriptor))]
[JsonSerializable(typeof(AiProviderDescriptor))]
[JsonSerializable(typeof(AiProviderProfileSummary))]
[JsonSerializable(typeof(SavePersonalProviderProfileRequest))]
[JsonSerializable(typeof(UpdateProviderProfileSelectionRequest))]
[JsonSerializable(typeof(RotateProviderProfileKeyRequest))]
[JsonSerializable(typeof(RemoveProviderProfileRequest))]
[JsonSerializable(typeof(TestProviderProfileConnectionRequest))]
[JsonSerializable(typeof(ProviderConnectionTestResult))]
[JsonSerializable(typeof(AiJobProviderSelection))]
[JsonSerializable(typeof(PinJobProviderRequest))]
[JsonSerializable(typeof(AiProviderCatalogResponse))]
[JsonSerializable(typeof(AiTokenUsageSummary))]
[JsonSerializable(typeof(AiExecutionTelemetryRecord))]
[JsonSerializable(typeof(AccountSignInRequest))]
[JsonSerializable(typeof(AccountSessionStatus))]
[JsonSerializable(typeof(GuidedIntentSnapshot))]
[JsonSerializable(typeof(GuidedQuestionAnswerRequest))]
[JsonSerializable(typeof(GuidedQuestionAnswerResponse))]
[JsonSerializable(typeof(GuidedQuestionSnapshotRequest))]
[JsonSerializable(typeof(GuidedQuestionCommand))]
public partial class ReviteerJsonContext : JsonSerializerContext
{
}
