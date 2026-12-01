#if REVIT_API_AVAILABLE
using Autodesk.Revit.DB;
using Reviteer.RevitBridge.Features.AnnotationPrototype;

namespace Reviteer.RevitBridge.Features.DimensionAndTag;

public sealed class RevitDimensionAndTagAdapter(RevitAnnotationAdapter annotationAdapter)
{
    private readonly RevitAnnotationAdapter _annotationAdapter = annotationAdapter
        ?? throw new ArgumentNullException(nameof(annotationAdapter));

    public void ApplyAnnotations(
        Document doc,
        DimensionAndTagPlan plan,
        IReadOnlyDictionary<string, ViewPlan> plansByLevelId,
        IReadOnlyDictionary<string, long> createdElementIds,
        ICollection<string> warnings)
    {
        ArgumentNullException.ThrowIfNull(doc);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(plansByLevelId);
        ArgumentNullException.ThrowIfNull(createdElementIds);
        ArgumentNullException.ThrowIfNull(warnings);

        foreach (var levelPlan in plan.LevelPlans)
        {
            if (!plansByLevelId.TryGetValue(levelPlan.LevelId, out var view))
            {
                continue;
            }

            var referenceMap = BuildReferenceMap(doc, createdElementIds);
            foreach (var chain in levelPlan.DimensionChains)
            {
                _annotationAdapter.CreateChainedDimension(doc, view, chain, referenceMap);
            }

            foreach (var tag in levelPlan.TagPlacements)
            {
                if (!createdElementIds.TryGetValue(tag.TargetId, out var nativeId))
                {
                    continue;
                }

                var element = doc.GetElement(new ElementId(nativeId));
                if (element is null || !element.IsValidObject)
                {
                    continue;
                }

                var location = RevitAnnotationAdapter.ToRevitXyz(tag.PlacedCenterMm, view.GenLevel?.Elevation ?? 0.0);
                try
                {
                    IndependentTag.Create(
                        doc,
                        view.Id,
                        new Reference(element),
                        tag.NeedsLeader,
                        TagMode.TM_ADDBY_CATEGORY,
                        TagOrientation.Horizontal,
                        location);
                }
                catch (Exception ex)
                {
                    warnings.Add($"[Annotations] Failed to place tag for '{tag.TargetId}': {ex.Message}");
                }
            }
        }
    }

    private static Dictionary<string, Reference> BuildReferenceMap(
        Document doc,
        IReadOnlyDictionary<string, long> createdElementIds)
    {
        var map = new Dictionary<string, Reference>(StringComparer.Ordinal);
        foreach (var (modelId, nativeId) in createdElementIds)
        {
            var element = doc.GetElement(new ElementId(nativeId));
            if (element is Grid grid)
            {
                map[$"grid:{modelId}"] = new Reference(grid);
            }
            else if (element is Wall wall)
            {
                map[$"wall:{modelId}"] = new Reference(wall);
            }
        }

        return map;
    }
}
#endif
