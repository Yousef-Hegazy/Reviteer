#if REVIT_API_AVAILABLE
using Autodesk.Revit.DB;
using Microsoft.Extensions.Logging.Abstractions;
using Reviteer.Contracts;
using Reviteer.RevitBridge.Features.AnnotationPrototype;
using Reviteer.RevitBridge.Features.DimensionAndTag;
using Reviteer.RevitBridge.Features.ScheduleGeneration;
using Reviteer.RevitBridge.Features.SheetPacking;
using Reviteer.RevitBridge.Features.ViewGeneration;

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
        if (view.CropBoxActive) view.CropBoxActive = false;
        if (view.CropBoxVisible) view.CropBoxVisible = false;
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
        ICollection<string> warnings,
        ViewPlan? view = null)
    {
        view ??= GetOrCreateFloorPlan(doc, level, warnings);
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
        ICollection<string> warnings,
        SemanticBuildingModel? model = null,
        IReadOnlyDictionary<string, long>? createdElementIds = null)
    {
        if (options is null || !(options.GenerateFloorPlans || options.GenerateElevations || options.GenerateSchedules || options.GenerateAnnotations || options.GenerateRoofPlan || options.GenerateSections > 0 || options.GenerateSheets))
        {
            return;
        }

        using var tx = new Transaction(doc, "Reviteer documentation");
        if (tx.Start() != TransactionStatus.Started)
        {
            warnings.Add("[Documentation] Could not start documentation transaction; views, sheets and schedules were skipped.");
            return;
        }

        var failureOptions = tx.GetFailureHandlingOptions();
        failureOptions.SetFailuresPreprocessor(new DocumentationFailuresPreprocessor());
        failureOptions.SetClearAfterRollback(true);
        failureOptions.SetDelayedMiniWarnings(false);
        tx.SetFailureHandlingOptions(failureOptions);

        var levels = new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>()
            .OrderBy(x => x.Elevation)
            .ThenBy(x => x.Id.Value)
            .ToArray();

        var effectiveModel = model ?? new SemanticBuildingModel
        {
            Levels = levels.Select(l => new BuildingLevel(
                l.Id.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
                l.Name,
                RevitUnitConversion.FeetToMillimeters(l.Elevation))).ToArray()
        };

        var levelsById = new Dictionary<string, Level>(StringComparer.Ordinal);
        foreach (var level in levels)
        {
            var fallbackKey = level.Id.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
            levelsById[fallbackKey] = level;
        }

        if (model is not null)
        {
            foreach (var modelLevel in model.Levels)
            {
                // Prefer the element id recorded when the level was created (survives renames);
                // fall back to name matching only for levels the build did not create.
                if (createdElementIds is not null
                    && createdElementIds.TryGetValue(modelLevel.Id, out var createdId)
                    && levels.FirstOrDefault(l => l.Id.Value == createdId) is { } createdLevel)
                {
                    levelsById[modelLevel.Id] = createdLevel;
                }
                else if (levels.FirstOrDefault(l => string.Equals(l.Name, modelLevel.Name, StringComparison.OrdinalIgnoreCase)) is { } byName)
                {
                    levelsById[modelLevel.Id] = byName;
                }
            }
        }

        var viewPlan = new ViewGenerationPlanner().Plan(new ViewGenerationRequest(effectiveModel, options));
        var generatedViews = GuardSection(doc, "Views", warnings,
            () => new RevitViewGenerationAdapter().CreateViews(doc, viewPlan, levelsById, warnings),
            new RevitGeneratedViews([], null, [], []));

        var schedulePlan = new ScheduleGenerationPlanner().Plan(new ScheduleGenerationRequest(options));
        var generatedSchedules = GuardSection(doc, "Schedules", warnings,
            () => new RevitScheduleGenerationAdapter().CreateSchedules(doc, schedulePlan, warnings),
            (IReadOnlyList<ViewSchedule>)[]);

        if (options.GenerateAnnotations)
        {
            GuardSection<bool>(doc, "Annotations", warnings, () =>
            {
                var protoOptions = new AnnotationPrototypeOptions();
                var dimTagPlan = new DimensionAndTagPlanner(
                    new ChainedDimensionLineBuilder(protoOptions),
                    new CollisionCheckedTagPlacer(protoOptions)).Plan(effectiveModel, options);

                var plansByLevelId = new Dictionary<string, ViewPlan>(StringComparer.Ordinal);
                for (var i = 0; i < viewPlan.FloorPlans.Count && i < generatedViews.FloorPlans.Count; i++)
                {
                    if (viewPlan.FloorPlans[i].LevelId is { } lvlId)
                    {
                        plansByLevelId[lvlId] = generatedViews.FloorPlans[i];
                    }
                }

                if (createdElementIds is not null)
                {
                    var annotationAdapter = new RevitAnnotationAdapter(NullLogger<RevitAnnotationAdapter>.Instance);
                    new RevitDimensionAndTagAdapter(annotationAdapter).ApplyAnnotations(
                        doc, dimTagPlan, plansByLevelId, createdElementIds, warnings);
                }
                else
                {
                    foreach (var wall in createdWalls)
                    {
                        if (!wall.IsValidObject)
                        {
                            continue;
                        }

                        var plan = generatedViews.FloorPlans.FirstOrDefault(x => x.GenLevel?.Id == wall.LevelId);
                        var curve = (wall.Location as LocationCurve)?.Curve;
                        if (plan is null || curve is null)
                        {
                            continue;
                        }

                        IndependentTag.Create(doc, plan.Id, new Reference(wall), false, TagMode.TM_ADDBY_CATEGORY, TagOrientation.Horizontal, curve.Evaluate(0.5, true));
                    }
                }

                return true;
            }, false);
        }

        if (options.GenerateSheets)
        {
            var sheetPlan = new SheetPackingPlanner().Plan(viewPlan, schedulePlan, options);
            var viewIdsByPlanId = new Dictionary<string, ElementId>(StringComparer.Ordinal);
            for (var i = 0; i < viewPlan.FloorPlans.Count && i < generatedViews.FloorPlans.Count; i++)
            {
                viewIdsByPlanId[viewPlan.FloorPlans[i].ViewId] = generatedViews.FloorPlans[i].Id;
            }
            if (viewPlan.RoofPlan is { } roofDesc && generatedViews.RoofPlan is not null)
            {
                viewIdsByPlanId[roofDesc.ViewId] = generatedViews.RoofPlan.Id;
            }
            if (viewPlan.ElevationMarker is { } markerPlan)
            {
                for (var i = 0; i < markerPlan.Views.Count && i < generatedViews.Elevations.Count; i++)
                {
                    viewIdsByPlanId[markerPlan.Views[i].ViewId] = generatedViews.Elevations[i].Id;
                }
            }
            for (var i = 0; i < viewPlan.Sections.Count && i < generatedViews.Sections.Count; i++)
            {
                viewIdsByPlanId[viewPlan.Sections[i].SectionId] = generatedViews.Sections[i].Id;
            }
            for (var i = 0; i < schedulePlan.Schedules.Count && i < generatedSchedules.Count; i++)
            {
                viewIdsByPlanId[schedulePlan.Schedules[i].ScheduleId] = generatedSchedules[i].Id;
            }

            GuardSection(doc, "Sheets", warnings,
                () => new RevitSheetPackingAdapter().CreateSheets(doc, sheetPlan, viewIdsByPlanId, warnings),
                (IReadOnlyList<ViewSheet>)[]);
        }

        if (tx.Commit() != TransactionStatus.Committed)
        {
            warnings.Add("[Documentation] Documentation transaction did not commit; generated views, sheets and schedules were discarded.");
        }
    }

    /// <summary>
    /// Runs one documentation section inside a sub-transaction. Any failure rolls back only that
    /// section and downgrades to a warning so the model itself still saves.
    /// </summary>
    private static T GuardSection<T>(Document doc, string section, ICollection<string> warnings, Func<T> action, T fallback)
    {
        using var sub = new SubTransaction(doc);
        if (sub.Start() != TransactionStatus.Started)
        {
            warnings.Add($"[{section}] Skipped: could not start sub-transaction.");
            return fallback;
        }

        try
        {
            var result = action();
            if (sub.Commit() == TransactionStatus.Committed)
            {
                return result;
            }

            warnings.Add($"[{section}] Skipped: sub-transaction did not commit.");
            return fallback;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (sub.GetStatus() == TransactionStatus.Started) sub.RollBack();
            warnings.Add($"[{section}] Skipped: {ex.Message}");
            return fallback;
        }
    }

    private sealed class DocumentationFailuresPreprocessor : IFailuresPreprocessor
    {
        public FailureProcessingResult PreprocessFailures(FailuresAccessor failuresAccessor)
        {
            failuresAccessor.DeleteAllWarnings();
            return FailureProcessingResult.Continue;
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
