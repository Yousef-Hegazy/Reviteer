using Reviteer.RevitBridge.Features.AnnotationPrototype;

namespace Reviteer.RevitBridge.Features.DimensionAndTag;

public sealed record LevelAnnotationPlan(
    string LevelId,
    string LevelName,
    IReadOnlyList<PlannedDimensionChain> DimensionChains,
    IReadOnlyList<TagPlacementResult> TagPlacements);

public sealed record DimensionAndTagPlan(
    IReadOnlyList<LevelAnnotationPlan> LevelPlans,
    int TotalChains,
    int TotalTags,
    int UnresolvedOverlapCount);
