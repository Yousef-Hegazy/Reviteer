using System.Text.Json;
using Reviteer.Contracts;
using Reviteer.RevitBridge.Features.ExecutionHost;
using Reviteer.RevitBridge.Features.ModelBuilder;
#if REVIT_API_AVAILABLE
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.UI;
#endif

namespace Reviteer.RevitBridge.Features.NamedPipeServer;

public sealed class PipeOpenDocumentCommandHandler(IRevitCommandDispatcher dispatcher) : IRevitPipeCommandHandler
{
    public string Method => "openDocument";

    public async Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.PayloadJson)) throw new JsonException("Open document request is required.");
        var payload = JsonSerializer.Deserialize(request.PayloadJson, ReviteerJsonContext.Default.OpenRevitDocumentRequest)
            ?? throw new JsonException("Open document request cannot be null.");

        var full = Path.GetFullPath(payload.Path);
        if (!Path.IsPathFullyQualified(payload.Path)
            || !string.Equals(Path.GetExtension(full), ".rvt", StringComparison.OrdinalIgnoreCase)
            || !string.Equals(full, payload.Path, StringComparison.OrdinalIgnoreCase)
            || !File.Exists(full))
        {
            throw new ArgumentException("An existing canonical absolute .rvt path is required.");
        }

#if REVIT_API_AVAILABLE
        var opened = await dispatcher.EnqueueAsync("openDocument", context =>
        {
            var ui = context.NativeUiApplication as UIApplication
                ?? throw new InvalidOperationException("Revit UI application is unavailable.");
            var uiDoc = ui.OpenAndActivateDocument(full);
            var doc = uiDoc.Document;
            var view3D = new FilteredElementCollector(doc)
                .OfClass(typeof(View3D))
                .Cast<View3D>()
                .Where(v => !v.IsTemplate && !v.IsPerspective)
                .OrderByDescending(v => string.Equals(v.Name, "Reviteer 3D", StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(v => string.Equals(v.Name, "{3D}", StringComparison.OrdinalIgnoreCase))
                .ThenBy(v => v.Id.Value)
                .FirstOrDefault();

            if (view3D is not null && uiDoc.ActiveView?.Id != view3D.Id)
            {
                uiDoc.ActiveView = view3D;
            }

            var activeView = uiDoc.ActiveView;
            var (visibleWalls, visibleElements, visibleBounds, _, _, visibleStairs, _) = InspectActiveView(doc, activeView);
            var textNoteCount = new FilteredElementCollector(doc)
                .OfClass(typeof(TextNote))
                .WhereElementIsNotElementType()
                .GetElementCount();
            var cadUnderlayCount = new FilteredElementCollector(doc)
                .OfClass(typeof(ImportInstance))
                .WhereElementIsNotElementType()
                .GetElementCount();
            var (sharedOriginMm, trueNorthAngleDeg, projectBasePointMm, surveyPointMm) =
                RevitSharedCoordinatesHelper.ReadDocumentCoordinates(doc);
            var controlPointResults = payload.ControlPoints is { Count: > 0 }
                ? RevitSharedCoordinatesHelper.VerifyControlPoints(doc, payload.ControlPoints)
                : null;
            var floorPlans = InspectFloorPlans(doc);
            var openings = InspectOpenings(doc);
            var totalDoors = openings.Count(o => o.Kind == "Door");
            var totalWindows = openings.Count(o => o.Kind == "Window");
            var levels = InspectLevels(doc);
            var floors = InspectFloors(doc);
            var roofs = InspectRoofs(doc);
            var shafts = InspectShaftOpenings(doc);
            var stairs = InspectStairs(doc);
            var sections = InspectSections(doc);
            return new OpenRevitDocumentResponse(
                Opened: true,
                ActiveViewName: activeView?.Name,
                Is3DView: activeView is View3D,
                VisibleWallCount: visibleWalls,
                VisibleElementCount: visibleElements,
                VisibleBoundsMm: visibleBounds,
                TextNoteCount: textNoteCount,
                SharedOriginMm: sharedOriginMm,
                TrueNorthAngleDeg: trueNorthAngleDeg,
                ProjectBasePointMm: projectBasePointMm,
                SurveyPointMm: surveyPointMm,
                ControlPointResults: controlPointResults,
                FloorPlans: floorPlans,
                TotalDoorCount: totalDoors,
                TotalWindowCount: totalWindows,
                Openings: openings,
                TotalFloorCount: floors.Length,
                TotalRoofCount: roofs.Length,
                TotalShaftOpeningCount: shafts.Length,
                Levels: levels,
                Floors: floors,
                Roofs: roofs,
                ShaftOpenings: shafts,
                TotalStairCount: stairs.Length,
                CadUnderlayCount: cadUnderlayCount,
                Stairs: stairs,
                Sections: sections,
                ActiveViewStairCount: visibleStairs,
                ActiveViewDetailLevel: activeView?.DetailLevel.ToString(),
                ActiveViewDisplayStyle: activeView?.DisplayStyle.ToString());
        }, cancellationToken).ConfigureAwait(false);
        return new(request.Id, true, JsonSerializer.Serialize(opened, ReviteerJsonContext.Default.OpenRevitDocumentResponse));
#else
        _ = dispatcher;
        return new(request.Id, true, JsonSerializer.Serialize(
            new OpenRevitDocumentResponse(false, "Revit API is unavailable for this build."),
            ReviteerJsonContext.Default.OpenRevitDocumentResponse));
#endif
    }

#if REVIT_API_AVAILABLE
    private static (int WallCount, int ElementCount, DocumentViewBoundsMm? BoundsMm, int DoorCount, int WindowCount, int StairCount, int CadUnderlayCount) InspectActiveView(Document doc, View? activeView)
    {
        if (activeView is null)
        {
            return (0, 0, null, 0, 0, 0, 0);
        }

        var filter = new ElementMulticategoryFilter(new[]
        {
            BuiltInCategory.OST_Walls,
            BuiltInCategory.OST_Floors,
            BuiltInCategory.OST_Roofs,
            BuiltInCategory.OST_ShaftOpening,
            BuiltInCategory.OST_Stairs,
            BuiltInCategory.OST_Columns,
            BuiltInCategory.OST_StructuralColumns,
            BuiltInCategory.OST_Doors,
            BuiltInCategory.OST_Windows
        });
        var elements = new FilteredElementCollector(doc, activeView.Id)
            .WherePasses(filter)
            .WhereElementIsNotElementType()
            .ToElements();

        var cadUnderlayCount = new FilteredElementCollector(doc, activeView.Id)
            .OfClass(typeof(ImportInstance))
            .WhereElementIsNotElementType()
            .GetElementCount();

        var wallCount = 0;
        var doorCount = 0;
        var windowCount = 0;
        var stairCount = 0;
        var hasBounds = false;
        double minX = double.PositiveInfinity, minY = double.PositiveInfinity;
        double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;

        foreach (var element in elements)
        {
            if (element is Wall)
            {
                wallCount++;
            }
            else if (element is Stairs || element.Category?.BuiltInCategory == BuiltInCategory.OST_Stairs)
            {
                stairCount++;
            }
            else if (element.Category?.BuiltInCategory == BuiltInCategory.OST_Doors)
            {
                doorCount++;
            }
            else if (element.Category?.BuiltInCategory == BuiltInCategory.OST_Windows)
            {
                windowCount++;
            }

            var box = element.get_BoundingBox(activeView) ?? element.get_BoundingBox(null);
            if (box is null)
            {
                continue;
            }

            hasBounds = true;
            minX = Math.Min(minX, UnitUtils.ConvertFromInternalUnits(box.Min.X, UnitTypeId.Millimeters));
            minY = Math.Min(minY, UnitUtils.ConvertFromInternalUnits(box.Min.Y, UnitTypeId.Millimeters));
            maxX = Math.Max(maxX, UnitUtils.ConvertFromInternalUnits(box.Max.X, UnitTypeId.Millimeters));
            maxY = Math.Max(maxY, UnitUtils.ConvertFromInternalUnits(box.Max.Y, UnitTypeId.Millimeters));
        }

        return (
            wallCount,
            elements.Count,
            hasBounds ? new DocumentViewBoundsMm(minX, minY, maxX, maxY) : null,
            doorCount,
            windowCount,
            stairCount,
            cadUnderlayCount);
    }

    private static ReopenedOpeningInfo[] InspectOpenings(Document doc)
    {
        var filter = new ElementMulticategoryFilter(new[] { BuiltInCategory.OST_Doors, BuiltInCategory.OST_Windows });
        var instances = new FilteredElementCollector(doc)
            .WherePasses(filter)
            .WhereElementIsNotElementType()
            .OfType<FamilyInstance>()
            .OrderBy(fi => fi.Id.Value)
            .ToArray();

        var results = new List<ReopenedOpeningInfo>(instances.Length);
        foreach (var fi in instances)
        {
            var kind = fi.Category?.BuiltInCategory == BuiltInCategory.OST_Doors ? "Door" : "Window";
            var symbol = fi.Symbol;
            var level = doc.GetElement(fi.LevelId) as Level;
            var hostId = fi.Host?.Id.Value ?? -1;
            var widthFt = symbol?.get_Parameter(BuiltInParameter.FAMILY_WIDTH_PARAM)?.AsDouble()
                ?? symbol?.get_Parameter(BuiltInParameter.DOOR_WIDTH)?.AsDouble()
                ?? symbol?.get_Parameter(BuiltInParameter.WINDOW_WIDTH)?.AsDouble() ?? 0;
            var heightFt = symbol?.get_Parameter(BuiltInParameter.FAMILY_HEIGHT_PARAM)?.AsDouble()
                ?? symbol?.get_Parameter(BuiltInParameter.DOOR_HEIGHT)?.AsDouble()
                ?? symbol?.get_Parameter(BuiltInParameter.WINDOW_HEIGHT)?.AsDouble() ?? 0;
            var sillFt = fi.get_Parameter(BuiltInParameter.INSTANCE_SILL_HEIGHT_PARAM)?.AsDouble() ?? 0;
            var loc = (fi.Location as LocationPoint)?.Point;
            results.Add(new ReopenedOpeningInfo(
                Kind: kind,
                FamilyName: symbol?.FamilyName ?? string.Empty,
                TypeName: symbol?.Name ?? string.Empty,
                LevelName: level?.Name ?? string.Empty,
                HostWallId: hostId,
                WidthMm: Math.Round(UnitUtils.ConvertFromInternalUnits(widthFt, UnitTypeId.Millimeters), 1),
                HeightMm: Math.Round(UnitUtils.ConvertFromInternalUnits(heightFt, UnitTypeId.Millimeters), 1),
                SillHeightMm: Math.Round(UnitUtils.ConvertFromInternalUnits(sillFt, UnitTypeId.Millimeters), 1),
                PositionXMm: loc is null ? 0 : Math.Round(UnitUtils.ConvertFromInternalUnits(loc.X, UnitTypeId.Millimeters), 1),
                PositionYMm: loc is null ? 0 : Math.Round(UnitUtils.ConvertFromInternalUnits(loc.Y, UnitTypeId.Millimeters), 1),
                HandFlipped: fi.HandFlipped,
                FacingFlipped: fi.FacingFlipped));
        }

        return results.ToArray();
    }

    private static ReopenedLevelInfo[] InspectLevels(Document doc)
        => new FilteredElementCollector(doc)
            .OfClass(typeof(Level))
            .Cast<Level>()
            .OrderBy(l => l.Elevation)
            .ThenBy(l => l.Id.Value)
            .Select(l => new ReopenedLevelInfo(
                l.Id.Value,
                l.Name,
                UnitUtils.ConvertFromInternalUnits(l.Elevation, UnitTypeId.Millimeters)))
            .ToArray();

    private static ReopenedFloorInfo[] InspectFloors(Document doc)
    {
        var floors = new FilteredElementCollector(doc)
            .OfClass(typeof(Floor))
            .WhereElementIsNotElementType()
            .Cast<Floor>()
            .OrderBy(f => f.Id.Value)
            .ToArray();

        var results = new List<ReopenedFloorInfo>(floors.Length);
        foreach (var floor in floors)
        {
            var level = doc.GetElement(floor.LevelId) as Level;
            var levelName = level?.Name ?? string.Empty;
            var elevMm = level is null ? 0.0 : UnitUtils.ConvertFromInternalUnits(level.Elevation, UnitTypeId.Millimeters);
            var offsetFeet = floor.get_Parameter(BuiltInParameter.FLOOR_HEIGHTABOVELEVEL_PARAM)?.AsDouble() ?? 0.0;
            var offsetMm = UnitUtils.ConvertFromInternalUnits(offsetFeet, UnitTypeId.Millimeters);
            var thicknessFeet = floor.FloorType?.GetCompoundStructure()?.GetWidth() ?? 0.0;
            var thicknessMm = UnitUtils.ConvertFromInternalUnits(thicknessFeet, UnitTypeId.Millimeters);
            var sketch = doc.GetElement(floor.SketchId) as Sketch;
            var loopCount = sketch?.Profile.Size ?? 1;
            results.Add(new ReopenedFloorInfo(
                floor.Id.Value,
                levelName,
                elevMm,
                offsetMm,
                thicknessMm,
                loopCount,
                loopCount > 1));
        }

        return results.ToArray();
    }

    private static ReopenedRoofInfo[] InspectRoofs(Document doc)
    {
        var roofs = new FilteredElementCollector(doc)
            .OfClass(typeof(RoofBase))
            .WhereElementIsNotElementType()
            .Cast<RoofBase>()
            .OrderBy(r => r.Id.Value)
            .ToArray();

        var results = new List<ReopenedRoofInfo>(roofs.Length);
        foreach (var roof in roofs)
        {
            var level = doc.GetElement(roof.LevelId) as Level;
            var levelName = level?.Name ?? string.Empty;
            var elevMm = level is null ? 0.0 : UnitUtils.ConvertFromInternalUnits(level.Elevation, UnitTypeId.Millimeters);
            var offsetFeet = roof.get_Parameter(BuiltInParameter.ROOF_LEVEL_OFFSET_PARAM)?.AsDouble() ?? 0.0;
            var offsetMm = UnitUtils.ConvertFromInternalUnits(offsetFeet, UnitTypeId.Millimeters);
            var thicknessFeet = roof.RoofType?.GetCompoundStructure()?.GetWidth() ?? 0.0;
            var thicknessMm = UnitUtils.ConvertFromInternalUnits(thicknessFeet, UnitTypeId.Millimeters);
            var slopeParam = roof.get_Parameter(BuiltInParameter.ROOF_SLOPE)?.AsDouble() ?? 0.0;
            results.Add(new ReopenedRoofInfo(
                roof.Id.Value,
                levelName,
                elevMm,
                offsetMm,
                thicknessMm,
                Math.Round(slopeParam * 100.0, 2)));
        }

        return results.ToArray();
    }

    private static ReopenedShaftOpeningInfo[] InspectShaftOpenings(Document doc)
    {
        var openings = new FilteredElementCollector(doc)
            .OfCategory(BuiltInCategory.OST_ShaftOpening)
            .WhereElementIsNotElementType()
            .OrderBy(e => e.Id.Value)
            .ToArray();

        var results = new List<ReopenedShaftOpeningInfo>(openings.Length);
        foreach (var opening in openings)
        {
            var baseLevelId = opening.get_Parameter(BuiltInParameter.WALL_BASE_CONSTRAINT)?.AsElementId() ?? ElementId.InvalidElementId;
            var topLevelId = opening.get_Parameter(BuiltInParameter.WALL_HEIGHT_TYPE)?.AsElementId() ?? ElementId.InvalidElementId;
            var baseLevel = doc.GetElement(baseLevelId) as Level;
            var topLevel = doc.GetElement(topLevelId) as Level;
            var baseOffsetMm = UnitUtils.ConvertFromInternalUnits(
                opening.get_Parameter(BuiltInParameter.WALL_BASE_OFFSET)?.AsDouble() ?? 0.0,
                UnitTypeId.Millimeters);
            var topOffsetMm = UnitUtils.ConvertFromInternalUnits(
                opening.get_Parameter(BuiltInParameter.WALL_TOP_OFFSET)?.AsDouble() ?? 0.0,
                UnitTypeId.Millimeters);
            results.Add(new ReopenedShaftOpeningInfo(
                opening.Id.Value,
                baseLevel?.Name ?? string.Empty,
                topLevel?.Name,
                baseOffsetMm,
                topOffsetMm));
        }

        return results.ToArray();
    }

    private static ReopenedFloorPlanInfo[] InspectFloorPlans(Document doc)
    {
        var plans = new FilteredElementCollector(doc)
            .OfClass(typeof(ViewPlan))
            .Cast<ViewPlan>()
            .Where(v => !v.IsTemplate && v.ViewType == ViewType.FloorPlan && v.GenLevel is not null)
            .OrderBy(v => v.GenLevel!.Elevation)
            .ThenBy(v => v.Id.Value)
            .ToArray();

        var results = new List<ReopenedFloorPlanInfo>(plans.Length);
        foreach (var plan in plans)
        {
            var level = plan.GenLevel!;
            var (wallCount, elementCount, boundsMm, doorCount, windowCount, stairCount, cadUnderlayCount) = InspectActiveView(doc, plan);
            var notes = new FilteredElementCollector(doc, plan.Id)
                .OfClass(typeof(TextNote))
                .WhereElementIsNotElementType()
                .Cast<TextNote>()
                .Where(n => n.OwnerViewId == plan.Id)
                .OrderBy(n => n.Id.Value)
                .Select(n =>
                {
                    var dir = n.BaseDirection;
                    var rotDeg = Math.Round(Math.Atan2(dir.Y, dir.X) * 180.0 / Math.PI, 3);
                    return new ReopenedTextNoteInfo(
                        Text: n.Text?.Trim() ?? string.Empty,
                        OwnerViewName: plan.Name,
                        OwnerLevelName: level.Name,
                        PositionXMm: Math.Round(UnitUtils.ConvertFromInternalUnits(n.Coord.X, UnitTypeId.Millimeters), 3),
                        PositionYMm: Math.Round(UnitUtils.ConvertFromInternalUnits(n.Coord.Y, UnitTypeId.Millimeters), 3),
                        RotationDeg: rotDeg);
                })
                .ToArray();

            results.Add(new ReopenedFloorPlanInfo(
                ViewName: plan.Name,
                LevelName: level.Name,
                ElevationMm: Math.Round(UnitUtils.ConvertFromInternalUnits(level.Elevation, UnitTypeId.Millimeters), 3),
                VisibleWallCount: wallCount,
                VisibleElementCount: elementCount,
                TextNoteCount: notes.Length,
                VisibleBoundsMm: boundsMm,
                TextNotes: notes,
                VisibleDoorCount: doorCount,
                VisibleWindowCount: windowCount,
                VisibleStairCount: stairCount,
                VisibleCadUnderlayCount: cadUnderlayCount,
                DetailLevel: plan.DetailLevel.ToString(),
                DisplayStyle: plan.DisplayStyle.ToString()));
        }

        return results.ToArray();
    }

    private static ReopenedStairInfo[] InspectStairs(Document doc)
    {
        var stairs = new FilteredElementCollector(doc)
            .OfClass(typeof(Stairs))
            .WhereElementIsNotElementType()
            .Cast<Stairs>()
            .OrderBy(s => s.Id.Value)
            .ToArray();

        var results = new List<ReopenedStairInfo>(stairs.Length);
        foreach (var stair in stairs)
        {
            var type = doc.GetElement(stair.GetTypeId()) as StairsType;
            var baseLevelId = stair.get_Parameter(BuiltInParameter.STAIRS_BASE_LEVEL_PARAM)?.AsElementId() ?? stair.LevelId;
            var topLevelId = stair.get_Parameter(BuiltInParameter.STAIRS_TOP_LEVEL_PARAM)?.AsElementId();
            var baseLevel = baseLevelId != ElementId.InvalidElementId ? doc.GetElement(baseLevelId) as Level : null;
            var topLevel = topLevelId is not null && topLevelId != ElementId.InvalidElementId ? doc.GetElement(topLevelId) as Level : null;
            var matId = stair.GetMaterialIds(false).FirstOrDefault();
            var matName = matId is not null && matId != ElementId.InvalidElementId
                ? (doc.GetElement(matId) as Material)?.Name
                : null;
            results.Add(new ReopenedStairInfo(
                ElementId: stair.Id.Value,
                TypeName: type?.Name ?? string.Empty,
                BaseLevelName: baseLevel?.Name ?? string.Empty,
                TopLevelName: topLevel?.Name,
                ActualRiserCount: stair.ActualRisersNumber,
                ActualRiserHeightMm: Math.Round(UnitUtils.ConvertFromInternalUnits(stair.ActualRiserHeight, UnitTypeId.Millimeters), 2),
                ActualTreadDepthMm: Math.Round(UnitUtils.ConvertFromInternalUnits(stair.ActualTreadDepth, UnitTypeId.Millimeters), 2),
                RunCount: stair.GetStairsRuns().Count,
                LandingCount: stair.GetStairsLandings().Count,
                MaterialName: matName));
        }

        return results.ToArray();
    }

    private static ReopenedSectionInfo[] InspectSections(Document doc)
    {
        var sections = new FilteredElementCollector(doc)
            .OfClass(typeof(ViewSection))
            .Cast<ViewSection>()
            .Where(v => !v.IsTemplate && v.ViewType == ViewType.Section)
            .OrderBy(v => v.Id.Value)
            .ToArray();

        var results = new List<ReopenedSectionInfo>(sections.Length);
        foreach (var sec in sections)
        {
            var (wallCount, elementCount, boundsMm, _, _, stairCount, _) = InspectActiveView(doc, sec);
            results.Add(new ReopenedSectionInfo(
                ViewName: sec.Name,
                VisibleWallCount: wallCount,
                VisibleStairCount: stairCount,
                VisibleElementCount: elementCount,
                VisibleBoundsMm: boundsMm,
                DetailLevel: sec.DetailLevel.ToString(),
                DisplayStyle: sec.DisplayStyle.ToString()));
        }

        return results.ToArray();
    }
#endif
}
