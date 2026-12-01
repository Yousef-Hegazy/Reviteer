using Reviteer.Contracts;
using Reviteer.RevitBridge.Features.AnnotationPrototype;

namespace Reviteer.RevitBridge.Features.ViewGeneration;

public enum GeneratedViewKind
{
    FloorPlan,
    RoofPlan,
    Elevation,
    Section,
    ThreeDimensional
}

public enum ElevationDirection
{
    North,
    South,
    East,
    West
}

public sealed record ViewGenerationRequest(
    SemanticBuildingModel Model,
    DocumentGenerationOptions? Options = null,
    FirmProfile? Profile = null);

public sealed record ViewDescriptor(
    string ViewId,
    string Name,
    GeneratedViewKind Kind,
    string? LevelId,
    string? LevelName,
    string? ViewTemplateName,
    int Scale = 100,
    ElevationDirection? Direction = null,
    BoundingBox2D? CropBoundsMm = null);

public sealed record ElevationMarkerPlan(
    string MarkerId,
    string HostPlanId,
    Point2 MarkerOriginMm,
    IReadOnlyList<ViewDescriptor> Views);

public sealed record CrossSectionPlan(
    string SectionId,
    string Name,
    Point2 StartMm,
    Point2 EndMm,
    double MinElevationMm,
    double MaxElevationMm,
    double DepthMm,
    string? ViewTemplateName,
    int Scale = 50);

public sealed record ViewGenerationPlan(
    IReadOnlyList<ViewDescriptor> FloorPlans,
    ViewDescriptor? RoofPlan,
    ElevationMarkerPlan? ElevationMarker,
    IReadOnlyList<CrossSectionPlan> Sections,
    BoundingBox2D ModelBoundsMm);
