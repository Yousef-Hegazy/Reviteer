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

    public static void EnsureFittedIsometricStartingView(Document doc, ICollection<string> warnings)
    {
        var view3DType = new FilteredElementCollector(doc)
            .OfClass(typeof(ViewFamilyType))
            .Cast<ViewFamilyType>()
            .Where(t => t.ViewFamily == ViewFamily.ThreeDimensional)
            .OrderBy(t => t.Id.Value)
            .FirstOrDefault();
        if (view3DType is null)
        {
            warnings.Add("[Views] No 3D view family type found in template; could not create starting 3D view.");
            return;
        }

        using var tx = new Transaction(doc, "Reviteer starting 3D view");
        if (tx.Start() != TransactionStatus.Started)
        {
            warnings.Add("[Views] Could not start transaction for starting 3D view.");
            return;
        }

        try
        {
            var view3D = new FilteredElementCollector(doc)
                .OfClass(typeof(View3D))
                .Cast<View3D>()
                .Where(v => !v.IsTemplate && !v.IsPerspective)
                .OrderByDescending(v => string.Equals(v.Name, "Reviteer 3D", StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(v => string.Equals(v.Name, "{3D}", StringComparison.OrdinalIgnoreCase))
                .ThenBy(v => v.Id.Value)
                .FirstOrDefault();

            if (view3D is null)
            {
                view3D = View3D.CreateIsometric(doc, view3DType.Id);
                var usedViewNames = new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>()
                    .Select(v => v.Name)
                    .Where(n => !string.IsNullOrWhiteSpace(n))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                usedViewNames.Remove(view3D.Name);
                var targetName = ElementNameResolver.ResolveUniqueName("Reviteer 3D", usedViewNames, fallbackPrefix: "Reviteer 3D");
                RevitParameterHelper.TrySetName(view3D, targetName, "Reviteer 3D", $"View {view3D.Id.Value}", warnings);
            }

            if (view3D.ViewTemplateId != ElementId.InvalidElementId)
            {
                view3D.ViewTemplateId = ElementId.InvalidElementId;
            }

            try { view3D.DetailLevel = ViewDetailLevel.Medium; } catch { /* View template or discipline may lock detail level. */ }
            try { view3D.DisplayStyle = DisplayStyle.ShadingWithEdges; } catch { /* View may restrict display style. */ }
            if (view3D.IsSectionBoxActive) view3D.IsSectionBoxActive = false;
            if (view3D.CropBoxActive) view3D.CropBoxActive = false;
            if (view3D.CropBoxVisible) view3D.CropBoxVisible = false;

            if (TryComputeModelBounds(doc, out var min, out var max))
            {
                var center = (min + max) * 0.5;
                var diag = Math.Max((max - min).GetLength(), 10.0);
                var forward = new XYZ(-1.0, 1.0, -0.75).Normalize();
                var right = forward.CrossProduct(XYZ.BasisZ).Normalize();
                var up = right.CrossProduct(forward).Normalize();
                var eye = center - (forward * (diag * 1.4));
                view3D.SetOrientation(new ViewOrientation3D(eye, up, forward));
            }

            var startingSettings = StartingViewSettings.GetStartingViewSettings(doc);
            if (startingSettings is not null && startingSettings.IsAcceptableStartingView(view3D.Id))
            {
                startingSettings.ViewId = view3D.Id;
            }
            else
            {
                warnings.Add($"[Views] View '{view3D.Name}' could not be assigned as StartingViewSettings.");
            }

            if (tx.Commit() != TransactionStatus.Committed)
            {
                warnings.Add("[Views] Starting 3D view transaction did not commit.");
            }
        }
        catch (Exception ex)
        {
            if (tx.GetStatus() == TransactionStatus.Started)
            {
                tx.RollBack();
            }
            warnings.Add($"[Views] Could not configure starting 3D view: {ex.Message}");
        }
    }

    private static bool TryComputeModelBounds(Document doc, out XYZ min, out XYZ max)
    {
        var filter = new ElementMulticategoryFilter(new[]
        {
            BuiltInCategory.OST_Walls,
            BuiltInCategory.OST_Floors,
            BuiltInCategory.OST_Columns,
            BuiltInCategory.OST_StructuralColumns,
            BuiltInCategory.OST_Doors,
            BuiltInCategory.OST_Windows
        });
        var elements = new FilteredElementCollector(doc)
            .WherePasses(filter)
            .WhereElementIsNotElementType()
            .ToElements();

        var hasBounds = false;
        double minX = double.PositiveInfinity, minY = double.PositiveInfinity, minZ = double.PositiveInfinity;
        double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity, maxZ = double.NegativeInfinity;

        foreach (var el in elements)
        {
            var box = el.get_BoundingBox(null);
            if (box is null) continue;
            hasBounds = true;
            minX = Math.Min(minX, box.Min.X);
            minY = Math.Min(minY, box.Min.Y);
            minZ = Math.Min(minZ, box.Min.Z);
            maxX = Math.Max(maxX, box.Max.X);
            maxY = Math.Max(maxY, box.Max.Y);
            maxZ = Math.Max(maxZ, box.Max.Z);
        }

        if (!hasBounds)
        {
            min = XYZ.Zero;
            max = XYZ.Zero;
            return false;
        }

        min = new XYZ(minX, minY, minZ);
        max = new XYZ(maxX, maxY, maxZ);
        return true;
    }
}
#endif
