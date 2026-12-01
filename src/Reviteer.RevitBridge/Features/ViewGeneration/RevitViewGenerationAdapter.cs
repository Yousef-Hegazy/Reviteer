#if REVIT_API_AVAILABLE
using Autodesk.Revit.DB;
using Reviteer.RevitBridge.Features.AnnotationPrototype;
using Reviteer.RevitBridge.Features.ModelBuilder;

namespace Reviteer.RevitBridge.Features.ViewGeneration;

public sealed record RevitGeneratedViews(
    IReadOnlyList<ViewPlan> FloorPlans,
    ViewPlan? RoofPlan,
    IReadOnlyList<ViewSection> Elevations,
    IReadOnlyList<ViewSection> Sections);

public sealed class RevitViewGenerationAdapter
{
    public RevitGeneratedViews CreateViews(
        Document doc,
        ViewGenerationPlan plan,
        IReadOnlyDictionary<string, Level> levelsById,
        ICollection<string> warnings)
    {
        ArgumentNullException.ThrowIfNull(doc);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(levelsById);
        ArgumentNullException.ThrowIfNull(warnings);

        var templates = new FilteredElementCollector(doc)
            .OfClass(typeof(View))
            .Cast<View>()
            .Where(v => v.IsTemplate)
            .ToList();

        var usedNames = new FilteredElementCollector(doc)
            .OfClass(typeof(View))
            .Cast<View>()
            .Select(v => v.Name)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var planType = new FilteredElementCollector(doc)
            .OfClass(typeof(ViewFamilyType))
            .Cast<ViewFamilyType>()
            .Where(t => t.ViewFamily == ViewFamily.FloorPlan)
            .OrderBy(t => t.Id.Value)
            .FirstOrDefault();

        var claimedPlanIds = new HashSet<long>();
        var floorPlans = new List<ViewPlan>();
        foreach (var descriptor in plan.FloorPlans)
        {
            if (planType is null || descriptor.LevelId is null || !levelsById.TryGetValue(descriptor.LevelId, out var level))
            {
                continue;
            }

            var view = CreateOrReusePlan(doc, planType, level, descriptor, templates, usedNames, claimedPlanIds, warnings);
            claimedPlanIds.Add(view.Id.Value);
            floorPlans.Add(view);
        }

        ViewPlan? roofPlan = null;
        if (plan.RoofPlan is { } roofDesc && planType is not null && roofDesc.LevelId is not null
            && levelsById.TryGetValue(roofDesc.LevelId, out var roofLevel))
        {
            roofPlan = CreateOrReusePlan(doc, planType, roofLevel, roofDesc, templates, usedNames, claimedPlanIds, warnings);
        }

        var elevations = new List<ViewSection>();
        if (plan.ElevationMarker is { } markerPlan)
        {
            var hostPlan = floorPlans.FirstOrDefault() ?? roofPlan;
            var elevType = new FilteredElementCollector(doc)
                .OfClass(typeof(ViewFamilyType))
                .Cast<ViewFamilyType>()
                .Where(t => t.ViewFamily == ViewFamily.Elevation)
                .OrderBy(t => t.Id.Value)
                .FirstOrDefault();

            if (hostPlan is not null && elevType is not null)
            {
                var origin = new XYZ(
                    RevitUnitConversion.MillimetersToFeet(markerPlan.MarkerOriginMm.X),
                    RevitUnitConversion.MillimetersToFeet(markerPlan.MarkerOriginMm.Y),
                    0.0);
                var marker = ElevationMarker.CreateElevationMarker(doc, elevType.Id, origin, 100);
                for (var i = 0; i < markerPlan.Views.Count && i < 4; i++)
                {
                    var elevView = marker.CreateElevation(doc, hostPlan.Id, i);
                    var elevDesc = markerPlan.Views[i];
                    var resolved = ElementNameResolver.ResolveUniqueName(elevDesc.Name, usedNames, "Elevation");
                    RevitParameterHelper.TrySetName(elevView, resolved, "Elevation", elevDesc.ViewId, warnings);
                    TryApplyTemplate(elevView, elevDesc.ViewTemplateName, templates);
                    elevations.Add(elevView);
                }
            }
        }

        var sections = new List<ViewSection>();
        if (plan.Sections.Count > 0)
        {
            var sectionType = new FilteredElementCollector(doc)
                .OfClass(typeof(ViewFamilyType))
                .Cast<ViewFamilyType>()
                .Where(t => t.ViewFamily == ViewFamily.Section)
                .OrderBy(t => t.Id.Value)
                .FirstOrDefault();

            if (sectionType is not null)
            {
                foreach (var secPlan in plan.Sections)
                {
                    var section = CreateSectionView(doc, sectionType, secPlan, templates, usedNames, warnings);
                    if (section is not null)
                    {
                        sections.Add(section);
                    }
                }
            }
        }

        return new RevitGeneratedViews(floorPlans, roofPlan, elevations, sections);
    }

    private static ViewPlan CreateOrReusePlan(
        Document doc,
        ViewFamilyType planType,
        Level level,
        ViewDescriptor descriptor,
        IReadOnlyList<View> templates,
        HashSet<string> usedNames,
        HashSet<long> claimedPlanIds,
        ICollection<string> warnings)
    {
        var existing = new FilteredElementCollector(doc)
            .OfClass(typeof(ViewPlan))
            .Cast<ViewPlan>()
            .Where(v => !v.IsTemplate && v.ViewType == ViewType.FloorPlan && v.GenLevel?.Id == level.Id && !claimedPlanIds.Contains(v.Id.Value))
            .OrderByDescending(v => string.Equals(v.Name, descriptor.Name, StringComparison.OrdinalIgnoreCase))
            .ThenBy(v => v.Id.Value)
            .FirstOrDefault();

        var view = existing ?? ViewPlan.Create(doc, planType.Id, level.Id);
        if (existing is null || !string.Equals(existing.Name, descriptor.Name, StringComparison.OrdinalIgnoreCase))
        {
            usedNames.Remove(view.Name);
            var resolved = ElementNameResolver.ResolveUniqueName(descriptor.Name, usedNames, "FloorPlan");
            RevitParameterHelper.TrySetName(view, resolved, "FloorPlan", descriptor.ViewId, warnings);
        }

        TryApplyTemplate(view, descriptor.ViewTemplateName, templates);
        if (view.CropBoxActive) view.CropBoxActive = false;
        if (view.CropBoxVisible) view.CropBoxVisible = false;
        try { view.DetailLevel = ViewDetailLevel.Medium; } catch { /* View template may lock detail level. */ }
        return view;
    }

    private static ViewSection? CreateSectionView(
        Document doc,
        ViewFamilyType sectionType,
        CrossSectionPlan secPlan,
        IReadOnlyList<View> templates,
        HashSet<string> usedNames,
        ICollection<string> warnings)
    {
        var p1 = new XYZ(RevitUnitConversion.MillimetersToFeet(secPlan.StartMm.X), RevitUnitConversion.MillimetersToFeet(secPlan.StartMm.Y), 0);
        var p2 = new XYZ(RevitUnitConversion.MillimetersToFeet(secPlan.EndMm.X), RevitUnitConversion.MillimetersToFeet(secPlan.EndMm.Y), 0);
        var dir = p2 - p1;
        var length = dir.GetLength();
        if (length < 1e-3)
        {
            return null;
        }

        var right = dir.Normalize();
        var up = XYZ.BasisZ;
        var viewDir = right.CrossProduct(up).Normalize();
        var mid = (p1 + p2) * 0.5;
        var minZ = RevitUnitConversion.MillimetersToFeet(secPlan.MinElevationMm);
        var maxZ = RevitUnitConversion.MillimetersToFeet(secPlan.MaxElevationMm);
        var halfDepth = RevitUnitConversion.MillimetersToFeet(secPlan.DepthMm * 0.5);

        var transform = Transform.Identity;
        transform.Origin = new XYZ(mid.X, mid.Y, (minZ + maxZ) * 0.5);
        transform.BasisX = right;
        transform.BasisY = up;
        transform.BasisZ = viewDir;

        var box = new BoundingBoxXYZ
        {
            Transform = transform,
            Min = new XYZ(-length * 0.5, -(maxZ - minZ) * 0.5, -halfDepth),
            Max = new XYZ(length * 0.5, (maxZ - minZ) * 0.5, halfDepth)
        };

        var section = ViewSection.CreateSection(doc, sectionType.Id, box);
        usedNames.Remove(section.Name);
        var resolved = ElementNameResolver.ResolveUniqueName(secPlan.Name, usedNames, "Section");
        RevitParameterHelper.TrySetName(section, resolved, "Section", secPlan.SectionId, warnings);
        TryApplyTemplate(section, secPlan.ViewTemplateName, templates);
        return section;
    }

    private static void TryApplyTemplate(View view, string? templateName, IReadOnlyList<View> templates)
    {
        if (string.IsNullOrWhiteSpace(templateName))
        {
            return;
        }

        var match = templates.FirstOrDefault(t =>
            t.ViewType == view.ViewType &&
            string.Equals(t.Name, templateName, StringComparison.OrdinalIgnoreCase));
        if (match is not null && view.IsValidViewTemplate(match.Id))
        {
            view.ViewTemplateId = match.Id;
        }
    }
}
#endif
