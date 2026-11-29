#if REVIT_API_AVAILABLE
using Autodesk.Revit.DB;
using Reviteer.Contracts;

namespace Reviteer.RevitBridge.Features.ModelBuilder;

/// <summary>
/// Floor-plan, room-separation, elevation, schedule, and annotation view helpers
/// extracted from <see cref="LiveModelBuildDocument"/> for modularity.
/// </summary>
internal static class RevitDocumentationHelper
{
    public static ViewPlan GetOrCreateFloorPlan(
        Document doc,
        Level level,
        ICollection<string> warnings,
        ViewFamilyType? planType = null)
    {
        var existing = new FilteredElementCollector(doc).OfClass(typeof(ViewPlan)).Cast<ViewPlan>()
            .Where(v => !v.IsTemplate && v.GenLevel?.Id == level.Id && v.ViewType == ViewType.FloorPlan)
            .OrderBy(v => v.Id.Value)
            .FirstOrDefault();
        if (existing is not null)
        {
            return existing;
        }

        planType ??= new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>()
            .Where(t => t.ViewFamily == ViewFamily.FloorPlan)
            .OrderBy(t => t.Id.Value)
            .FirstOrDefault()
            ?? throw new InvalidOperationException("No floor plan view type in template.");

        var usedViewNames = new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>()
            .Select(v => v.Name)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var view = ViewPlan.Create(doc, planType.Id, level.Id);
        var desiredSafe = ElementNameResolver.SanitizeRevitName(view.Name, "FloorPlan");
        if (!string.Equals(view.Name, desiredSafe, StringComparison.Ordinal) || usedViewNames.Contains(desiredSafe))
        {
            usedViewNames.Remove(view.Name);
            var resolved = ElementNameResolver.ResolveUniqueName(desiredSafe, usedViewNames, fallbackPrefix: "FloorPlan");
            if (!string.Equals(view.Name, resolved, StringComparison.Ordinal))
            {
                RevitParameterHelper.TrySetName(view, resolved, "FloorPlan", $"View {view.Id.Value}", warnings);
            }
        }

        return view;
    }

    public static void AddRoomBoundaries(
        Document doc,
        Level level,
        IReadOnlyList<SanitizedPoint3Feet> vertices,
        double minCurveLengthFeet,
        string roomId,
        ICollection<string> warnings)
    {
        var view = GetOrCreateFloorPlan(doc, level, warnings);
        var curves = new CurveArray();
        for (var i = 0; i < vertices.Count; i++)
        {
            var a = vertices[i];
            var b = vertices[(i + 1) % vertices.Count];
            var len = Math.Sqrt(((b.X - a.X) * (b.X - a.X)) + ((b.Y - a.Y) * (b.Y - a.Y)));
            if (len <= minCurveLengthFeet)
            {
                continue;
            }

            curves.Append(Line.CreateBound(new XYZ(a.X, a.Y, level.Elevation), new XYZ(b.X, b.Y, level.Elevation)));
        }

        if (curves.Size < 3)
        {
            warnings.Add($"Room {roomId}: fewer than 3 valid boundary edges for separation lines.");
            return;
        }

        var plane = SketchPlane.Create(doc, Plane.CreateByNormalAndOrigin(XYZ.BasisZ, new XYZ(0, 0, level.Elevation)));
        doc.Create.NewRoomBoundaryLines(plane, curves, view);
    }

    public static void CreateRequestedDocuments(
        Document doc,
        DocumentGenerationOptions? options,
        IReadOnlyList<Wall> createdWalls,
        ICollection<string> warnings)
    {
        if (options is null || !(options.GenerateFloorPlans || options.GenerateElevations || options.GenerateSchedules || options.GenerateAnnotations))
        {
            return;
        }

        using var tx = new Transaction(doc, "Reviteer documentation");
        if (tx.Start() != TransactionStatus.Started)
        {
            throw new InvalidOperationException("Could not start documentation transaction.");
        }

        var levels = new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>()
            .OrderBy(x => x.Elevation)
            .ThenBy(x => x.Id.Value)
            .ToArray();
        var planType = new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>()
            .FirstOrDefault(x => x.ViewFamily == ViewFamily.FloorPlan);
        var plans = new List<ViewPlan>();

        if (options.GenerateFloorPlans || options.GenerateElevations || options.GenerateAnnotations)
        {
            if (planType is null)
            {
                throw new InvalidOperationException("No floor plan view type in template.");
            }

            foreach (var level in levels)
            {
                var plan = options.GenerateFloorPlans
                    ? GetOrCreateFloorPlan(doc, level, warnings, planType)
                    : new FilteredElementCollector(doc).OfClass(typeof(ViewPlan)).Cast<ViewPlan>()
                        .FirstOrDefault(x => !x.IsTemplate && x.ViewType == ViewType.FloorPlan && x.GenLevel?.Id == level.Id);
                if (plan is not null)
                {
                    plans.Add(plan);
                }
            }

            if (plans.Count == 0 && (options.GenerateElevations || options.GenerateAnnotations))
            {
                throw new InvalidOperationException("A floor plan is required to create elevations or annotations.");
            }
        }

        if (options.GenerateElevations)
        {
            var type = new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>()
                .FirstOrDefault(x => x.ViewFamily == ViewFamily.Elevation)
                ?? throw new InvalidOperationException("No elevation view type in template.");
            foreach (var plan in plans)
            {
                var marker = ElevationMarker.CreateElevationMarker(doc, type.Id, XYZ.Zero, 100);
                for (var i = 0; i < 4; i++)
                {
                    marker.CreateElevation(doc, plan.Id, i);
                }
            }
        }

        if (options.GenerateSchedules)
        {
            ViewSchedule.CreateSchedule(doc, new ElementId(BuiltInCategory.OST_Walls));
        }

        if (options.GenerateAnnotations)
        {
            foreach (var wall in createdWalls)
            {
                if (!wall.IsValidObject)
                {
                    continue;
                }

                var plan = plans.FirstOrDefault(x => x.GenLevel?.Id == wall.LevelId);
                if (plan is null)
                {
                    continue;
                }

                var curve = (wall.Location as LocationCurve)?.Curve;
                if (curve is null)
                {
                    continue;
                }

                IndependentTag.Create(doc, plan.Id, new Reference(wall), false, TagMode.TM_ADDBY_CATEGORY, TagOrientation.Horizontal, curve.Evaluate(0.5, true));
            }
        }

        if (tx.Commit() != TransactionStatus.Committed)
        {
            throw new InvalidOperationException("Documentation transaction failed.");
        }
    }
}
#endif
