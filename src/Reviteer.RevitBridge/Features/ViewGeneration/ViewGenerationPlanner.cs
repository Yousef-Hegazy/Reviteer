using Reviteer.Contracts;
using Reviteer.RevitBridge.Features.AnnotationPrototype;
using Reviteer.RevitBridge.Features.ModelBuilder;

namespace Reviteer.RevitBridge.Features.ViewGeneration;

public interface IViewGenerationPlanner
{
    ViewGenerationPlan Plan(ViewGenerationRequest request);
}

/// <summary>
/// Deterministic planner for floor plans, roof plan, 4 cardinal elevations,
/// cross sections, and view template bindings.
/// </summary>
public sealed class ViewGenerationPlanner : IViewGenerationPlanner
{
    private const double DefaultCropPaddingMm = 2500.0;
    private const double DefaultSectionOverhangMm = 2000.0;
    private const double DefaultSectionDepthMm = 6000.0;

    public ViewGenerationPlan Plan(ViewGenerationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Model);

        var options = request.Options ?? new DocumentGenerationOptions(true, true, true, true);
        var model = request.Model;
        var bounds = ComputeModelBounds(model);
        var cropBounds = ExpandBounds(bounds, DefaultCropPaddingMm);

        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var orderedLevels = model.Levels
            .OrderBy(l => l.ElevationMm)
            .ThenBy(l => l.Id, StringComparer.Ordinal)
            .ToArray();

        var floorPlans = new List<ViewDescriptor>();
        if (options.GenerateFloorPlans)
        {
            foreach (var level in orderedLevels)
            {
                var baseName = ElementNameResolver.SanitizeRevitName($"{level.Name} - Floor Plan", "FloorPlan");
                var uniqueName = ElementNameResolver.ResolveUniqueName(baseName, usedNames, "FloorPlan");
                floorPlans.Add(new ViewDescriptor(
                    ViewId: $"plan:{level.Id}",
                    Name: uniqueName,
                    Kind: GeneratedViewKind.FloorPlan,
                    LevelId: level.Id,
                    LevelName: level.Name,
                    ViewTemplateName: ResolveTemplateName(request.Profile, GeneratedViewKind.FloorPlan),
                    Scale: 100,
                    CropBoundsMm: cropBounds));
            }
        }

        ViewDescriptor? roofPlan = null;
        if (options.GenerateRoofPlan && orderedLevels.Length > 0)
        {
            var roofLevel = orderedLevels.LastOrDefault(l =>
                l.Name.Contains("roof", StringComparison.OrdinalIgnoreCase)) ?? orderedLevels[^1];
            var roofBase = ElementNameResolver.SanitizeRevitName($"{roofLevel.Name} - Roof Plan", "RoofPlan");
            var roofName = ElementNameResolver.ResolveUniqueName(roofBase, usedNames, "RoofPlan");
            roofPlan = new ViewDescriptor(
                ViewId: $"roof:{roofLevel.Id}",
                Name: roofName,
                Kind: GeneratedViewKind.RoofPlan,
                LevelId: roofLevel.Id,
                LevelName: roofLevel.Name,
                ViewTemplateName: ResolveTemplateName(request.Profile, GeneratedViewKind.RoofPlan),
                Scale: 100,
                CropBoundsMm: cropBounds);
        }

        ElevationMarkerPlan? elevationMarker = null;
        if (options.GenerateElevations)
        {
            var hostPlanId = floorPlans.FirstOrDefault()?.ViewId
                ?? roofPlan?.ViewId
                ?? (orderedLevels.Length > 0 ? $"plan:{orderedLevels[0].Id}" : "plan:default");
            var markerOrigin = new Point2(
                (bounds.MinX + bounds.MaxX) * 0.5,
                (bounds.MinY + bounds.MaxY) * 0.5);
            var elevationTemplate = ResolveTemplateName(request.Profile, GeneratedViewKind.Elevation);
            var directions = new[]
            {
                ElevationDirection.North,
                ElevationDirection.East,
                ElevationDirection.South,
                ElevationDirection.West
            };

            var elevationViews = new List<ViewDescriptor>(directions.Length);
            foreach (var dir in directions)
            {
                var baseName = ElementNameResolver.SanitizeRevitName($"Elevation - {dir}", "Elevation");
                var uniqueName = ElementNameResolver.ResolveUniqueName(baseName, usedNames, "Elevation");
                elevationViews.Add(new ViewDescriptor(
                    ViewId: $"elev:{dir.ToString().ToLowerInvariant()}",
                    Name: uniqueName,
                    Kind: GeneratedViewKind.Elevation,
                    LevelId: null,
                    LevelName: null,
                    ViewTemplateName: elevationTemplate,
                    Scale: 100,
                    Direction: dir,
                    CropBoundsMm: cropBounds));
            }

            elevationMarker = new ElevationMarkerPlan(
                MarkerId: "elev-marker:primary",
                HostPlanId: hostPlanId,
                MarkerOriginMm: markerOrigin,
                Views: elevationViews);
        }

        var sections = new List<CrossSectionPlan>();
        var sectionCount = Math.Max(0, options.GenerateSections);
        if (sectionCount > 0)
        {
            var minZ = orderedLevels.Length > 0 ? orderedLevels[0].ElevationMm - 1000.0 : -1000.0;
            var maxZ = orderedLevels.Length > 0 ? orderedLevels[^1].ElevationMm + 4500.0 : 4500.0;
            var centerX = (bounds.MinX + bounds.MaxX) * 0.5;
            var centerY = (bounds.MinY + bounds.MaxY) * 0.5;
            if (model.Stairs.Count > 0 && model.Stairs[0].Boundary.Count > 0)
            {
                var stairPts = model.Stairs[0].Boundary;
                centerX = (stairPts.Min(p => p.X) + stairPts.Max(p => p.X)) * 0.5;
                centerY = (stairPts.Min(p => p.Y) + stairPts.Max(p => p.Y)) * 0.5;
            }
            var sectionTemplate = ResolveTemplateName(request.Profile, GeneratedViewKind.Section);

            for (var i = 0; i < sectionCount; i++)
            {
                var isLongitudinal = i % 2 == 0;
                var letter = (char)('A' + (i % 26));
                var baseName = ElementNameResolver.SanitizeRevitName($"Section {letter}-{letter}", "Section");
                var uniqueName = ElementNameResolver.ResolveUniqueName(baseName, usedNames, "Section");

                Point2 start;
                Point2 end;
                if (isLongitudinal)
                {
                    var offset = i == 0 ? 0.0 : (i / 2) * 1500.0;
                    var y = centerY + offset;
                    start = new Point2(bounds.MinX - DefaultSectionOverhangMm, y);
                    end = new Point2(bounds.MaxX + DefaultSectionOverhangMm, y);
                }
                else
                {
                    var offset = i == 1 ? 0.0 : ((i - 1) / 2) * 1500.0;
                    var x = centerX + offset;
                    start = new Point2(x, bounds.MinY - DefaultSectionOverhangMm);
                    end = new Point2(x, bounds.MaxY + DefaultSectionOverhangMm);
                }

                sections.Add(new CrossSectionPlan(
                    SectionId: $"section:{i + 1}",
                    Name: uniqueName,
                    StartMm: start,
                    EndMm: end,
                    MinElevationMm: minZ,
                    MaxElevationMm: maxZ,
                    DepthMm: DefaultSectionDepthMm,
                    ViewTemplateName: sectionTemplate,
                    Scale: 50));
            }
        }

        return new ViewGenerationPlan(
            FloorPlans: floorPlans,
            RoofPlan: roofPlan,
            ElevationMarker: elevationMarker,
            Sections: sections,
            ModelBoundsMm: bounds);
    }

    internal static string ResolveTemplateName(FirmProfile? profile, GeneratedViewKind kind)
    {
        var prefix = string.IsNullOrWhiteSpace(profile?.RegionalStyle?.RegionCode)
            ? "Reviteer"
            : $"Reviteer_{ElementNameResolver.SanitizeRevitName(profile.RegionalStyle.RegionCode, "KSA")}";

        return kind switch
        {
            GeneratedViewKind.FloorPlan => $"{prefix}_FloorPlan",
            GeneratedViewKind.RoofPlan => $"{prefix}_RoofPlan",
            GeneratedViewKind.Elevation => $"{prefix}_Elevation",
            GeneratedViewKind.Section => $"{prefix}_Section",
            _ => $"{prefix}_3D"
        };
    }

    internal static BoundingBox2D ComputeModelBounds(SemanticBuildingModel model)
    {
        var minX = double.PositiveInfinity;
        var minY = double.PositiveInfinity;
        var maxX = double.NegativeInfinity;
        var maxY = double.NegativeInfinity;

        void Include(Point2 p)
        {
            if (p.X < minX) minX = p.X;
            if (p.Y < minY) minY = p.Y;
            if (p.X > maxX) maxX = p.X;
            if (p.Y > maxY) maxY = p.Y;
        }

        foreach (var wall in model.Walls)
        {
            Include(wall.Start);
            Include(wall.End);
        }

        foreach (var col in model.Columns)
        {
            Include(col.Position);
        }

        foreach (var slab in model.FloorSlabs)
        {
            foreach (var pt in slab.Boundary) Include(pt);
        }

        foreach (var roof in model.Roofs)
        {
            foreach (var pt in roof.Boundary) Include(pt);
        }

        foreach (var grid in model.Grids)
        {
            Include(grid.Start);
            Include(grid.End);
        }

        if (double.IsInfinity(minX))
        {
            return new BoundingBox2D(0, 0, 10000, 10000);
        }

        return new BoundingBox2D(minX, minY, maxX, maxY);
    }

    private static BoundingBox2D ExpandBounds(BoundingBox2D bounds, double paddingMm) =>
        new(bounds.MinX - paddingMm, bounds.MinY - paddingMm, bounds.MaxX + paddingMm, bounds.MaxY + paddingMm);
}
