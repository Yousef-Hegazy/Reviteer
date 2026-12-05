using System.Text.Json.Serialization;

namespace Reviteer.Contracts;

[JsonConverter(typeof(JsonStringEnumConverter<CadFileRole>))]
public enum CadFileRole
{
    PrimaryPlan,
    FloorPlan,
    Xref,
    SiteSurvey,
    Elevation,
    Section,
    Detail,
    Building,
    Reference
}

[JsonConverter(typeof(JsonStringEnumConverter<CadRegionRole>))]
public enum CadRegionRole
{
    Building,
    Storey,
    SectionElevation,
    Detail,
    Reference
}

[JsonConverter(typeof(JsonStringEnumConverter<CadRegionRoleConfidence>))]
public enum CadRegionRoleConfidence
{
    Confident,
    Uncertain,
    Confirmed
}

[JsonConverter(typeof(JsonStringEnumConverter<CadUnitResolutionStatus>))]
public enum CadUnitResolutionStatus
{
    Verified,
    UnitlessNeedsScale,
    ContradictoryUnits,
    ExplicitOverride,
    KnownDistanceVerified
}

[JsonConverter(typeof(JsonStringEnumConverter<CadAlignmentStatus>))]
public enum CadAlignmentStatus
{
    Resolved,
    Rebased,
    Unresolved,
    Blocked
}

public sealed record CadTransformSpec(
    double MillimetersPerUnit,
    Point3 SourceOriginMm,
    Point3 TargetOffsetMm,
    double RotationDeg,
    bool IsRebased,
    int SourceInsUnits,
    string UnitEvidence);

public sealed record KnownDistanceCheck(
    double MeasuredDrawingUnits,
    double KnownDistanceMm,
    double ImpliedMillimetersPerUnit,
    double RelativeErrorPercent,
    bool Passed,
    bool ApplyDerivedScale = false);

public sealed record CadRegionOverride(
    string RegionId,
    CadRegionRole? Role = null,
    string? LevelName = null,
    double? ElevationMm = null);

public sealed record CadFileCoordinationOverride(
    string Path,
    CadFileRole? Role = null,
    string? LevelName = null,
    double? ElevationMm = null,
    double? ExplicitMillimetersPerUnit = null,
    double? TranslationXMm = null,
    double? TranslationYMm = null,
    double? RotationDeg = null,
    KnownDistanceCheck? KnownDistanceCheck = null,
    bool ConfirmContradictoryUnits = false,
    IReadOnlyList<CadRegionOverride>? Regions = null);

public sealed record CadXrefDiagnostic(
    string Code,
    string Severity,
    string HostFile,
    string RawXrefPath,
    string? ResolvedPath = null,
    string? BlockName = null,
    string? InsertId = null,
    IReadOnlyList<string>? Chain = null,
    string Message = "");

public sealed record CadFileCoordinationSummary(
    string FileId,
    string FileName,
    string Path,
    CadFileRole Role,
    int DetectedInsUnits,
    string DetectedUnitLabel,
    CadUnitResolutionStatus UnitStatus,
    double? SuggestedMillimetersPerUnit,
    double EffectiveMillimetersPerUnit,
    string UnitEvidence,
    IReadOnlyList<double> SampleWidthsInDrawingUnits,
    Point3? ExtentMinDrawingUnits,
    Point3? ExtentMaxDrawingUnits,
    CadAlignmentStatus AlignmentStatus,
    string AlignmentMethod,
    CadTransformSpec Transform,
    KnownDistanceCheck? KnownDistanceCheck,
    int XrefCount,
    int ResolvedXrefCount,
    IReadOnlyList<string> BlockingReasons,
    string? LevelName = null,
    double ElevationMm = 0);

public sealed record CadRegionSummary(
    string RegionId,
    string FilePath,
    string FileName,
    CadRegionRole Role,
    string? SampleText,
    int ElementCount,
    Point2 BoundsMinMm,
    Point2 BoundsMaxMm,
    string? AssignedLevelName = null,
    double? AssignedElevationMm = null,
    string? DatumSource = null,
    CadRegionRoleConfidence RoleConfidence = CadRegionRoleConfidence.Confident,
    string? RoleEvidence = null,
    string? RoleUncertaintyReason = null);

public sealed record LevelStackPreviewItem(
    string LevelId,
    string LevelName,
    double ElevationMm,
    double FloorToFloorHeightMm,
    string FloorRole,
    string SourceFileName,
    string? SourceRegionId,
    HeightSourceTier DatumSource,
    string DatumEvidence,
    string AlignmentMethod,
    bool UsesProfileDefault,
    double AlignmentResidualMm = 0,
    bool IsAmbiguousAlignment = false,
    string? AlignmentEvidence = null);

public sealed record CadCoordinationDecision(
    bool CanBuild,
    bool RequiresCoordinateAlignment,
    Point3 SharedOriginMm,
    double TrueNorthAngleDeg,
    CadAlignmentStatus AlignmentStatus,
    IReadOnlyList<string> BlockingReasons,
    IReadOnlyList<CadFileCoordinationSummary> Files,
    IReadOnlyList<CadXrefDiagnostic> XrefDiagnostics,
    IReadOnlyList<CadRegionSummary>? Regions = null,
    IReadOnlyList<LevelStackPreviewItem>? LevelAssignments = null);

public sealed record InspectCadCoordinationRequest(
    IReadOnlyList<string> CadPaths,
    IReadOnlyList<CadFileCoordinationOverride>? Overrides = null,
    bool ArabicCadNormalization = true,
    bool RequireCoordinateAlignment = false,
    string? ProfilePath = null);

public sealed record CoordinateControlPoint(
    string Name,
    Point3 SurveyMm,
    Point3 LocalMm,
    double ToleranceMm = 1.0);

public sealed record ControlPointVerificationResult(
    string Name,
    Point3 ExpectedSurveyMm,
    Point3 ActualSurveyMm,
    double ErrorMm,
    double ToleranceMm,
    bool Passed);
