#if REVIT_API_AVAILABLE
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.DB.Structure;
using Reviteer.Contracts;
using Reviteer.RevitBridge.Features.ExecutionHost;

namespace Reviteer.RevitBridge.Features.ModelBuilder;

internal sealed partial class LiveModelBuildDocument
{
    private (string Key, Element Element)? CreateLevelItem(BuildingLevel x)
    {
        var elevCheck = RevitGeometrySanitizer.ValidateElevationMm(x.ElevationMm, $"level '{x.Name}' ({x.Id})");
        if (!elevCheck.IsValid)
        {
            _warnings.Add($"[Levels] {elevCheck.Warning}");
            return null;
        }

        var level = CreateOrReuseLevel(x, elevCheck.Point.Z);
        return (x.Id, level);
    }

    private Level CreateOrReuseLevel(BuildingLevel x, double targetElevationFt)
    {
        _existingLevels ??= new FilteredElementCollector(_doc).OfClass(typeof(Level)).Cast<Level>()
            .OrderBy(l => l.Elevation).ThenBy(l => l.Id.Value).ToList();
        _usedLevelNames ??= _existingLevels.Select(l => l.Name)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        _claimedLevelIds ??= [];

        var snapshots = _existingLevels
            .Select(l => new ExistingLevelSnapshot(l.Id.Value, l.Name, l.Elevation))
            .ToArray();
        var resolution = ElementNameResolver.ResolveLevel(x.Name, targetElevationFt, snapshots, _usedLevelNames, _claimedLevelIds);

        if (resolution.Warning is not null) _warnings.Add(resolution.Warning);

        Level level;
        if (resolution.ExistingElementId is { } existingId)
        {
            level = _existingLevels.First(l => l.Id.Value == existingId);
            if (resolution.ShouldUpdateElevation) level.Elevation = targetElevationFt;
            if (resolution.ShouldRename && !string.Equals(level.Name, resolution.ResolvedName, StringComparison.Ordinal))
            {
                RevitParameterHelper.TrySetName(level, resolution.ResolvedName, "Level", $"Level {x.Id}", _warnings);
            }
        }
        else
        {
            level = Level.Create(_doc, targetElevationFt);
            RevitParameterHelper.TrySetName(level, resolution.ResolvedName, "Level", $"Level {x.Id}", _warnings);
            _existingLevels.Add(level);
            _claimedLevelIds.Add(level.Id.Value);
        }

        _levelElevationsFeet[x.Id] = level.Elevation;
        return level;
    }

    private (string Key, Element Element)? CreateGridItem(GridLine x)
    {
        var line = _sanitizer.SanitizeLine(x.Start, x.End, targetElevationFeet: 0.0, $"grid {x.Id}");
        if (!line.IsValid)
        {
            _warnings.Add($"[Grids] {line.Warning}");
            return null;
        }

        _usedGridNames ??= new FilteredElementCollector(_doc).OfClass(typeof(Grid)).Cast<Grid>()
            .Select(g => g.Name)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var resolvedName = ElementNameResolver.ResolveUniqueName(x.Name, _usedGridNames, fallbackPrefix: "G");
        if (!string.Equals(resolvedName, x.Name?.Trim(), StringComparison.Ordinal))
        {
            _warnings.Add($"Grid {x.Id}: renamed '{x.Name}' to '{resolvedName}' to avoid invalid, duplicate, or blank grid name.");
        }

        var grid = Grid.Create(_doc, Line.CreateBound(ToXyz(line.Start), ToXyz(line.End)));
        RevitParameterHelper.TrySetName(grid, resolvedName, "G", $"Grid {x.Id}", _warnings);
        return (x.Id, grid);
    }

    private (string Key, Element Element)? CreateWallItem(WallElement x, IDictionary<string, long> ids)
    {
        if (!TryGetLevel(ids, x.LevelId, ModelBuildPass.Walls, x.Id, out var baseLevel))
        {
            return null;
        }

        var line = _sanitizer.SanitizeLine(x.Start, x.End, baseLevel.Elevation, $"wall {x.Id}");
        if (!line.IsValid)
        {
            _warnings.Add($"[Walls] {line.Warning}");
            return null;
        }

        var wallPlan = LevelConstraintPlanner.PlanWallSafe(
            _levelElevationsFeet, x.LevelId, x.TopLevelId, x.HeightMm, _sanitizer.MinCurveLengthFeet, x.Id);
        if (wallPlan.Warning is not null)
        {
            _warnings.Add(wallPlan.Warning);
        }

        var baseZ = baseLevel.Elevation + wallPlan.BaseOffsetFeet;
        var topZ = baseZ + wallPlan.UnconnectedHeightFeet;
        if (!_sanitizer.TryRegisterWall(x.Id, line.Start, line.End, baseZ, topZ, _acceptedWalls, out var dupWarning))
        {
            _warnings.Add($"[Walls] {dupWarning}");
            return null;
        }

        var wallType = _typeLookup.ResolveWallType(x);
        if (wallType is null)
        {
            return null;
        }

        var wall = Wall.Create(
            _doc,
            Line.CreateBound(ToXyz(line.Start), ToXyz(line.End)),
            wallType.Id,
            baseLevel.Id,
            wallPlan.UnconnectedHeightFeet,
            wallPlan.BaseOffsetFeet,
            false,
            false);

        WallUtils.DisallowWallJoinAtEnd(wall, 0);
        WallUtils.DisallowWallJoinAtEnd(wall, 1);

        RevitParameterHelper.TrySetElementId(wall, BuiltInParameter.WALL_BASE_CONSTRAINT, baseLevel.Id, $"Wall {x.Id}", _warnings);
        RevitParameterHelper.TrySetDouble(wall, BuiltInParameter.WALL_BASE_OFFSET, wallPlan.BaseOffsetFeet, $"Wall {x.Id}", _warnings);

        if (wallPlan.UseTopConstraint
            && wallPlan.TopLevelId is not null
            && TryGetLevelElement(ids, wallPlan.TopLevelId, out var topLevel)
            && topLevel.Elevation + wallPlan.TopOffsetFeet > baseLevel.Elevation + wallPlan.BaseOffsetFeet + _sanitizer.MinCurveLengthFeet)
        {
            RevitParameterHelper.TrySetElementId(wall, BuiltInParameter.WALL_HEIGHT_TYPE, topLevel.Id, $"Wall {x.Id}", _warnings);
            RevitParameterHelper.TrySetDouble(wall, BuiltInParameter.WALL_TOP_OFFSET, wallPlan.TopOffsetFeet, $"Wall {x.Id}", _warnings);
        }
        else
        {
            RevitParameterHelper.TrySetDouble(wall, BuiltInParameter.WALL_USER_HEIGHT_PARAM, wallPlan.UnconnectedHeightFeet, $"Wall {x.Id}", _warnings);
        }

        _createdWalls.Add(wall);
        return (x.Id, wall);
    }

    private (string Key, Element Element)? CreateFloorItem(FloorSlab x, IDictionary<string, long> ids)
    {
        if (!TryGetLevel(ids, x.LevelId, ModelBuildPass.Floors, x.Id, out var baseLevel))
        {
            return null;
        }

        var loops = _sanitizer.SanitizeFloorLoops(x.Boundary, x.InnerBoundaries, $"floor {x.Id}");
        foreach (var w in loops.Warnings)
        {
            _warnings.Add($"[Floors] {w}");
        }

        if (!loops.IsValid)
        {
            return null;
        }

        var floorType = _typeLookup.ResolveFloorType(x);
        if (floorType is null)
        {
            return null;
        }

        var curveLoops = new List<CurveLoop>(1 + loops.InnerOpenings.Count)
        {
            BuildCurveLoop(loops.OuterLoop.Vertices)
        };
        foreach (var inner in loops.InnerOpenings)
        {
            curveLoops.Add(BuildCurveLoop(inner.Vertices));
        }

        var floor = Floor.Create(_doc, curveLoops, floorType.Id, baseLevel.Id);
        if (double.IsFinite(x.HeightOffsetMm))
        {
            RevitParameterHelper.TrySetDouble(
                floor,
                BuiltInParameter.FLOOR_HEIGHTABOVELEVEL_PARAM,
                RevitGeometrySanitizer.MillimetresToFeet(x.HeightOffsetMm),
                $"Floor {x.Id}",
                _warnings,
                "Height Offset From Level");
        }

        return (x.Id, floor);
    }

    private (string Key, Element Element)? CreateRoofItem(RoofElement x, IDictionary<string, long> ids)
    {
        if (!TryGetLevel(ids, x.LevelId, ModelBuildPass.Roofs, x.Id, out var baseLevel))
        {
            return null;
        }

        var loops = _sanitizer.SanitizeFloorLoops(x.Boundary, x.InnerBoundaries, $"roof {x.Id}");
        foreach (var w in loops.Warnings)
        {
            _warnings.Add($"[Roofs] {w}");
        }

        if (!loops.IsValid)
        {
            return null;
        }

        var roofType = _typeLookup.ResolveRoofType(x);
        if (roofType is null)
        {
            return null;
        }

        var curveArray = BuildCurveArray(loops.InnerOpenings.Select(i => i.Vertices).Prepend(loops.OuterLoop.Vertices));
        var footprintMapping = new ModelCurveArray();
        var roof = _doc.Create.NewFootPrintRoof(curveArray, baseLevel, roofType, out footprintMapping);

        if (double.IsFinite(x.HeightOffsetMm))
        {
            RevitParameterHelper.TrySetDouble(
                roof,
                BuiltInParameter.ROOF_LEVEL_OFFSET_PARAM,
                RevitGeometrySanitizer.MillimetresToFeet(x.HeightOffsetMm),
                $"Roof {x.Id}",
                _warnings,
                "Base Offset From Level");
        }

        if (footprintMapping is not null)
        {
            var applySlope = x.HasConfirmedSlope && double.IsFinite(x.SlopePercent) && x.SlopePercent > 0;
            var slopeRatio = applySlope ? x.SlopePercent / 100.0 : 0.0;
            foreach (ModelCurve mc in footprintMapping)
            {
                roof.set_DefinesSlope(mc, applySlope);
                if (applySlope)
                {
                    roof.set_SlopeAngle(mc, slopeRatio);
                }
            }
        }

        return (x.Id, roof);
    }

    private (string Key, Element Element)? CreateShaftItem(ShaftOpeningElement x, IDictionary<string, long> ids)
    {
        if (!TryGetLevel(ids, x.LevelId, ModelBuildPass.Shafts, x.Id, out var baseLevel))
        {
            return null;
        }

        var loop = _sanitizer.SanitizePolygonLoop(x.Boundary, targetElevationFeet: 0.0, $"shaft {x.Id}");
        if (!loop.IsValid)
        {
            if (loop.Warning is not null)
            {
                _warnings.Add($"[Shafts] {loop.Warning}");
            }

            return null;
        }

        Level? explicitTop = null;
        var hasExplicitTop = x.TopLevelId is not null
            && TryGetLevelElement(ids, x.TopLevelId, out explicitTop)
            && explicitTop.Elevation > baseLevel.Elevation + _sanitizer.MinCurveLengthFeet;
        var topLevel = hasExplicitTop ? explicitTop! : baseLevel;

        var curveArray = BuildCurveArray([loop.Vertices]);
        var opening = _doc.Create.NewOpening(baseLevel, topLevel, curveArray);

        if (double.IsFinite(x.BaseOffsetMm))
        {
            RevitParameterHelper.TrySetDouble(
                opening,
                BuiltInParameter.WALL_BASE_OFFSET,
                RevitGeometrySanitizer.MillimetresToFeet(x.BaseOffsetMm),
                $"Shaft {x.Id}",
                _warnings,
                "Base Offset");
        }

        var topOffsetMm = hasExplicitTop
            ? x.TopOffsetMm
            : (double.IsFinite(x.BaseOffsetMm) ? x.BaseOffsetMm : 0.0) + (double.IsFinite(x.HeightMm) && x.HeightMm > 0 ? x.HeightMm : 3000.0);
        if (double.IsFinite(topOffsetMm))
        {
            RevitParameterHelper.TrySetDouble(
                opening,
                BuiltInParameter.WALL_TOP_OFFSET,
                RevitGeometrySanitizer.MillimetresToFeet(topOffsetMm),
                $"Shaft {x.Id}",
                _warnings,
                "Top Offset");
        }

        return (x.Id, opening);
    }

    private (string Key, Element Element)? CreateStairItem(StairElement x, IDictionary<string, long> ids)
    {
        if (!TryGetLevel(ids, x.LevelId, ModelBuildPass.Stairs, x.Id, out var baseLevel))
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(x.TopLevelId)
            || !TryGetLevelElement(ids, x.TopLevelId, out var topLevel)
            || topLevel.Elevation <= baseLevel.Elevation + _sanitizer.MinCurveLengthFeet)
        {
            _warnings.Add($"[Stairs] Skipped {x.Id}: Valid TopLevelId above base level '{x.LevelId}' is required.");
            return null;
        }

        if (x.Runs.Count == 0)
        {
            _warnings.Add($"[Stairs] Skipped {x.Id}: No stair runs supported by CAD evidence.");
            return null;
        }

        var stairsTypes = new FilteredElementCollector(_doc)
            .OfClass(typeof(StairsType))
            .Cast<StairsType>()
            .OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var selectedType = !string.IsNullOrWhiteSpace(x.FamilyName)
            ? stairsTypes.FirstOrDefault(t => string.Equals(t.Name, x.FamilyName, StringComparison.OrdinalIgnoreCase)) ?? stairsTypes.FirstOrDefault()
            : stairsTypes.FirstOrDefault();

        using var scope = new StairsEditScope(_doc, $"Reviteer Stair {x.Id}");
        var stairId = scope.Start(baseLevel.Id, topLevel.Id);

        using (var tx = new Transaction(_doc, $"Reviteer Stair Components {x.Id}"))
        {
            if (tx.Start() != TransactionStatus.Started)
            {
                scope.Cancel();
                _warnings.Add($"[Stairs] Skipped {x.Id}: Could not start stair component transaction.");
                return null;
            }

            var stairTxOptions = tx.GetFailureHandlingOptions();
            new RevitFailuresPreprocessor(_processor).ConfigureFailureHandling(stairTxOptions);
            tx.SetFailureHandlingOptions(stairTxOptions);

            try
            {
                if (_doc.GetElement(stairId) is Stairs stairsElem)
                {
                    if (selectedType is not null && stairsElem.GetTypeId() != selectedType.Id)
                    {
                        stairsElem.ChangeTypeId(selectedType.Id);
                    }

                    if (x.RiserCount > 0)
                    {
                        stairsElem.DesiredRisersNumber = x.RiserCount;
                    }

                    if (double.IsFinite(x.TreadDepthMm) && x.TreadDepthMm > 0)
                    {
                        RevitParameterHelper.TrySetDouble(
                            stairsElem,
                            BuiltInParameter.STAIRS_ACTUAL_TREAD_DEPTH,
                            RevitGeometrySanitizer.MillimetresToFeet(x.TreadDepthMm),
                            $"Stair {x.Id}",
                            _warnings,
                            "Tread Depth");
                    }
                }

                var createdRuns = new List<StairsRun>();
                foreach (var runSpec in x.Runs)
                {
                    var runElevFeet = RevitGeometrySanitizer.MillimetresToFeet(runSpec.BaseElevationOffsetMm);
                    var runZ = baseLevel.Elevation + runElevFeet;
                    var p0 = new XYZ(
                        RevitGeometrySanitizer.MillimetresToFeet(runSpec.Start.X),
                        RevitGeometrySanitizer.MillimetresToFeet(runSpec.Start.Y),
                        runZ);
                    var p1 = new XYZ(
                        RevitGeometrySanitizer.MillimetresToFeet(runSpec.End.X),
                        RevitGeometrySanitizer.MillimetresToFeet(runSpec.End.Y),
                        runZ);
                    if (p0.DistanceTo(p1) <= _sanitizer.MinCurveLengthFeet)
                    {
                        continue;
                    }

                    var runLine = Line.CreateBound(p0, p1);
                    var run = StairsRun.CreateStraightRun(_doc, stairId, runLine, StairsRunJustification.Center);
                    if (double.IsFinite(runSpec.WidthMm) && runSpec.WidthMm > 0)
                    {
                        run.ActualRunWidth = RevitGeometrySanitizer.MillimetresToFeet(runSpec.WidthMm);
                    }

                    createdRuns.Add(run);
                }

                if (createdRuns.Count == 0)
                {
                    tx.RollBack();
                    scope.Cancel();
                    _warnings.Add($"[Stairs] Skipped {x.Id}: No valid straight runs could be constructed.");
                    return null;
                }

                if (createdRuns.Count >= 2)
                {
                    var autoLandings = StairsLanding.CreateAutomaticLanding(_doc, createdRuns[0].Id, createdRuns[1].Id);
                    if (autoLandings.Count == 0 && x.Landings.Count > 0)
                    {
                        var landingSpec = x.Landings[0];
                        var elevFeet = RevitGeometrySanitizer.MillimetresToFeet(landingSpec.ElevationOffsetMm);
                        var loopCheck = _sanitizer.SanitizePolygonLoop(landingSpec.Boundary, targetElevationFeet: 0.0, $"stair landing {x.Id}");
                        if (loopCheck.IsValid)
                        {
                            var loop = BuildCurveLoop(loopCheck.Vertices);
                            StairsLanding.CreateSketchedLanding(_doc, stairId, loop, elevFeet);
                        }
                    }
                }

                tx.Commit();
            }
            catch (Exception ex)
            {
                if (tx.GetStatus() == TransactionStatus.Started) tx.RollBack();
                scope.Cancel();
                _warnings.Add($"[Stairs] Skipped {x.Id}: {ex.Message}");
                return null;
            }
        }

        scope.Commit(new RevitFailuresPreprocessor(_processor));
        var committedStair = _doc.GetElement(stairId);
        return committedStair is not null ? (x.Id, committedStair) : null;
    }

    private (string Key, Element Element)? CreateColumnItem(ColumnElement x, IDictionary<string, long> ids)
    {
        if (!TryGetLevel(ids, x.LevelId, ModelBuildPass.Columns, x.Id, out var baseLevel))
        {
            return null;
        }

        var point = RevitGeometrySanitizer.SanitizePointMm(x.Position, targetElevationFeet: 0.0, $"column {x.Id}");
        if (!point.IsValid)
        {
            _warnings.Add($"[Columns] {point.Warning}");
            return null;
        }

        var columnSymbol = _typeLookup.ResolvePreActivatedSymbol(RevitElementCategoryKind.Column, x.FamilyName, x.WidthMm, x.DepthMm, x.Id);
        if (columnSymbol is null)
        {
            return null;
        }

        var colPlan = LevelConstraintPlanner.PlanColumnSafe(
            _levelElevationsFeet, x.LevelId, x.TopLevelId, x.HeightMm, _sanitizer.MinCurveLengthFeet, x.Id);
        if (colPlan.Warning is not null)
        {
            _warnings.Add(colPlan.Warning);
        }

        var structuralType = columnSymbol.Category?.Id.Value == (long)BuiltInCategory.OST_StructuralColumns
            ? StructuralType.Column
            : StructuralType.NonStructural;

        var instance = _doc.Create.NewFamilyInstance(
            new XYZ(point.Point.X, point.Point.Y, baseLevel.Elevation),
            columnSymbol,
            baseLevel,
            structuralType);

        RevitParameterHelper.TrySetElementId(instance, BuiltInParameter.FAMILY_BASE_LEVEL_PARAM, baseLevel.Id, $"Column {x.Id}", _warnings);
        RevitParameterHelper.TrySetDouble(instance, BuiltInParameter.FAMILY_BASE_LEVEL_OFFSET_PARAM, colPlan.BaseOffsetFeet, $"Column {x.Id}", _warnings);

        if (colPlan.HasTopConstraint
            && colPlan.TopLevelId is not null
            && TryGetLevelElement(ids, colPlan.TopLevelId, out var topLevel)
            && topLevel.Elevation > baseLevel.Elevation + _sanitizer.MinCurveLengthFeet)
        {
            RevitParameterHelper.TrySetElementId(instance, BuiltInParameter.FAMILY_TOP_LEVEL_PARAM, topLevel.Id, $"Column {x.Id}", _warnings);
            RevitParameterHelper.TrySetDouble(instance, BuiltInParameter.FAMILY_TOP_LEVEL_OFFSET_PARAM, colPlan.TopOffsetFeet, $"Column {x.Id}", _warnings);
        }

        if (double.IsFinite(x.RotationDeg) && Math.Abs(x.RotationDeg % 360.0) > 1e-6)
        {
            var axis = Line.CreateBound(new XYZ(point.Point.X, point.Point.Y, 0), new XYZ(point.Point.X, point.Point.Y, 1));
            ElementTransformUtils.RotateElement(_doc, instance.Id, axis, x.RotationDeg * Math.PI / 180.0);
        }

        return (x.Id, instance);
    }

    private (string Key, Element Element)? CreateOpeningItem(OpeningElement x, IDictionary<string, long> ids)
    {
        var openingTag = x.Kind == OpeningKind.Door ? "Doors" : "Windows";
        var hostWall = ids.TryGetValue(x.WallId, out var hostWallId)
            ? _doc.GetElement(new ElementId(hostWallId)) as Wall
            : null;
        var hostExists = hostWall is not null;
        var isHostValid = hostWall?.IsValidObject ?? false;
        var isCurtain = isHostValid && (hostWall!.WallType.Kind == WallKind.Curtain || hostWall.CurtainGrid is not null);
        var wallCurve = isHostValid ? (hostWall!.Location as LocationCurve)?.Curve : null;
        var hasBoundedCurve = wallCurve is not null && wallCurve.IsBound;

        var hostCheck = RevitGeometrySanitizer.ValidateOpeningHost(
            openingTag, x.Id, x.WallId, hostExists, isHostValid, isCurtain, hasBoundedCurve);
        if (!hostCheck.IsValid)
        {
            if (hostCheck.Warning is not null) _warnings.Add(hostCheck.Warning);
            return null;
        }

        var host = hostWall!;

        var categoryKind = x.Kind == OpeningKind.Door ? RevitElementCategoryKind.Door : RevitElementCategoryKind.Window;
        var symbol = _typeLookup.ResolvePreActivatedSymbol(categoryKind, x.FamilyName, x.WidthMm, x.HeightMm, x.Id);
        if (symbol is null)
        {
            return null;
        }

        if (symbol.Family?.FamilyPlacementType != FamilyPlacementType.OneLevelBasedHosted)
        {
            _warnings.Add($"[{openingTag}] Skipped {x.Id}: Family '{symbol.FamilyName}: {symbol.Name}' is not wall-hosted (OneLevelBasedHosted).");
            return null;
        }

        var p0 = wallCurve.GetEndPoint(0);
        var p1 = wallCurve.GetEndPoint(1);
        var wallHeightParam = host.get_Parameter(BuiltInParameter.WALL_USER_HEIGHT_PARAM);
        var wallHeightFeet = wallHeightParam is { StorageType: StorageType.Double } && wallHeightParam.AsDouble() > _sanitizer.MinCurveLengthFeet
            ? wallHeightParam.AsDouble()
            : RevitGeometrySanitizer.MillimetresToFeet(LevelConstraintPlanner.DefaultFallbackHeightMm);

        var placement = _sanitizer.SanitizeOpeningPlacement(
            x.Position,
            x.WidthMm,
            x.SillHeightMm,
            p0.X,
            p0.Y,
            p1.X,
            p1.Y,
            wallHeightFeet,
            x.Id);

        if (placement.Warning is not null)
        {
            _warnings.Add($"[{openingTag}] {placement.Warning}");
        }

        if (!placement.IsValid)
        {
            return null;
        }

        Level? openingLevel = null;
        if (!string.IsNullOrWhiteSpace(x.LevelId) && TryGetLevel(ids, x.LevelId, ModelBuildPass.Openings, x.Id, out var explicitLevel))
        {
            openingLevel = explicitLevel;
        }
        openingLevel ??= _doc.GetElement(host.LevelId) as Level;

        var baseElevation = openingLevel?.Elevation ?? 0.0;
        var point = new XYZ(placement.ProjectedXFeet, placement.ProjectedYFeet, baseElevation + placement.SillHeightFeet);
        var opening = openingLevel is not null
            ? _doc.Create.NewFamilyInstance(point, symbol, host, openingLevel, StructuralType.NonStructural)
            : _doc.Create.NewFamilyInstance(point, symbol, host, StructuralType.NonStructural);

        if (!opening.IsValidObject || opening.Host?.Id != host.Id)
        {
            _warnings.Add($"[{openingTag}] Skipped {x.Id}: Opening failed to host/cut into wall '{x.WallId}'.");
            if (opening.IsValidObject)
            {
                _doc.Delete(opening.Id);
            }
            return null;
        }

        if (x.FlipHand == true && opening.CanFlipHand && !opening.HandFlipped)
        {
            opening.flipHand();
        }
        if (x.FlipFacing == true && opening.CanFlipFacing && !opening.FacingFlipped)
        {
            opening.flipFacing();
        }

        if (x.Kind == OpeningKind.Window)
        {
            RevitParameterHelper.TrySetDouble(
                opening,
                BuiltInParameter.INSTANCE_SILL_HEIGHT_PARAM,
                placement.SillHeightFeet,
                $"Window {x.Id}",
                _warnings,
                "Sill Height");
        }

        return (x.Id, opening);
    }

    private (string Key, Element Element)? CreateRoomItem(RoomElement x, IDictionary<string, long> ids)
    {
        if (!TryGetLevel(ids, x.LevelId, ModelBuildPass.Rooms, x.Id, out var level))
        {
            return null;
        }

        var loop = _sanitizer.SanitizePolygonLoop(x.Boundary, targetElevationFeet: 0.0, $"room {x.Id}");
        if (!loop.IsValid)
        {
            _warnings.Add($"[Rooms] {loop.Warning}");
            return null;
        }

        var location = InteriorPointFeet(loop.Vertices);
        var room = _doc.Create.NewRoom(level, new UV(location.X, location.Y));
        if (room is null)
        {
            throw new InvalidOperationException($"Room {x.Id} could not be created.");
        }

        // Area checks and separation-line repair are deferred to FinalizeRooms so the pass
        // regenerates once instead of once per room.
        _pendingRooms.Add(new PendingRoom(room, level, loop.Vertices, x.Id));

        var safeName = ElementNameResolver.SanitizeRevitName(x.Name, "Room");
        RevitParameterHelper.TrySetName(room, safeName, "Room", $"Room {x.Id}", _warnings);
        var desiredNumber = !string.IsNullOrWhiteSpace(x.Number) ? x.Number : x.Id;
        var safeNumber = ElementNameResolver.SanitizeRevitName(desiredNumber, "Room");
        RevitParameterHelper.TrySetString(room, BuiltInParameter.ROOM_NUMBER, safeNumber, $"Room {x.Id}", _warnings, "Number");
        return (x.Id, room);
    }

    private sealed record PendingRoom(Room Room, Level Level, IReadOnlyList<SanitizedPoint3Feet> Vertices, string Id);

    private void FinalizeRooms()
    {
        if (_pendingRooms.Count == 0) return;
        _doc.Regenerate();
        var repaired = false;
        foreach (var pending in _pendingRooms)
        {
            if (!pending.Room.IsValidObject || pending.Room.Area > 0) continue;
            using var boundaryTransaction = new SubTransaction(_doc);
            if (boundaryTransaction.Start() == TransactionStatus.Started)
            {
                try
                {
                    RevitDocumentationHelper.AddRoomBoundaries(_doc, pending.Level, pending.Vertices, _sanitizer.MinCurveLengthFeet, pending.Id, _warnings, GetFloorPlan(pending.Level));
                    boundaryTransaction.Commit();
                    repaired = true;
                }
                catch (Exception ex)
                {
                    if (boundaryTransaction.GetStatus() == TransactionStatus.Started) boundaryTransaction.RollBack();
                    _warnings.Add($"Room {pending.Id}: could not create separation lines: {ex.Message}");
                }
            }
        }

        if (repaired) _doc.Regenerate();
        foreach (var pending in _pendingRooms)
        {
            if (pending.Room.IsValidObject && pending.Room.Area <= 0)
            {
                _warnings.Add($"Room {pending.Id} remains unenclosed after adding separation lines.");
            }
        }

        _pendingRooms.Clear();
    }

    private ViewPlan GetFloorPlan(Level level)
    {
        if (_planByLevelId.TryGetValue(level.Id.Value, out var cached) && cached.IsValidObject)
        {
            return cached;
        }

        var plan = RevitDocumentationHelper.GetOrCreateFloorPlan(_doc, level, _warnings);
        _planByLevelId[level.Id.Value] = plan;
        return plan;
    }

    private (string Key, Element Element)? CreateTextNoteItem(TextNoteElement x, IDictionary<string, long> ids)
    {
        if (!TryGetLevel(ids, x.LevelId, ModelBuildPass.TextNotes, x.Id, out var level))
        {
            return null;
        }

        var sanitizedText = SanitizeTextNoteContent(x.Text);
        if (string.IsNullOrWhiteSpace(sanitizedText))
        {
            _warnings.Add($"[TextNotes] Skipped {x.Id}: empty text content.");
            return null;
        }

        if (!double.IsFinite(x.Position.X) || !double.IsFinite(x.Position.Y))
        {
            _warnings.Add($"[TextNotes] Skipped {x.Id}: non-finite coordinates.");
            return null;
        }

        var plan = GetFloorPlan(level);
        var textType = _typeLookup.ResolveTextNoteType(x.HeightMm, plan.Scale);
        if (textType is null)
        {
            _warnings.Add($"[TextNotes] Skipped {x.Id}: no TextNoteType available.");
            return null;
        }

        var xFeet = UnitUtils.ConvertToInternalUnits(x.Position.X, UnitTypeId.Millimeters);
        var yFeet = UnitUtils.ConvertToInternalUnits(x.Position.Y, UnitTypeId.Millimeters);
        var options = new TextNoteOptions(textType.Id)
        {
            HorizontalAlignment = x.HorizontalAlignment switch
            {
                TextHorizontalJustification.Center => HorizontalTextAlignment.Center,
                TextHorizontalJustification.Right => HorizontalTextAlignment.Right,
                _ => HorizontalTextAlignment.Left
            },
            VerticalAlignment = x.VerticalAlignment switch
            {
                TextVerticalJustification.Top => VerticalTextAlignment.Top,
                TextVerticalJustification.Middle => VerticalTextAlignment.Middle,
                _ => VerticalTextAlignment.Bottom
            },
            Rotation = double.IsFinite(x.RotationDeg) ? x.RotationDeg * Math.PI / 180.0 : 0.0,
            KeepRotatedTextReadable = false
        };

        var note = TextNote.Create(_doc, plan.Id, new XYZ(xFeet, yFeet, 0), sanitizedText, options);
        if (note is null || !note.IsValidObject)
        {
            throw new InvalidOperationException($"TextNote {x.Id} could not be created.");
        }

        return (x.Id, note);
    }

    private static string SanitizeTextNoteContent(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var normalized = raw.Replace("\r\n", "\r", StringComparison.Ordinal).Replace("\n", "\r", StringComparison.Ordinal);
        var chars = normalized.Where(c => !char.IsControl(c) || c is '\r' or '\t').ToArray();
        return new string(chars).Trim();
    }
}
#endif
