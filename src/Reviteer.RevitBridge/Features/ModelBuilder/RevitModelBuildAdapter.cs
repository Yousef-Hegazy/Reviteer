#if REVIT_API_AVAILABLE
using System.Diagnostics;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;
using Reviteer.Contracts;
using Reviteer.RevitBridge.Features.ExecutionHost;

namespace Reviteer.RevitBridge.Features.ModelBuilder;

public sealed class RevitModelBuildAdapter(RevitFailureProcessor processor) : IRevitModelBuildAdapter
{
    public IModelBuildDocument Open(IRevitExecutionContext context, BuildRevitModelRequest request)
    {
        var ui = context.NativeUiApplication as UIApplication ?? throw new InvalidOperationException("Revit UI application is unavailable.");
        var doc = string.IsNullOrWhiteSpace(request.TemplatePath)
            ? ui.Application.NewProjectDocument(UnitSystem.Metric)
            : ui.Application.NewProjectDocument(request.TemplatePath);
        return new LiveModelBuildDocument(doc, processor, context.Failures, request.DocumentOptions);
    }
}

internal sealed class LiveModelBuildDocument : IModelBuildDocument
{
    private readonly Document _doc;
    private readonly RevitFailureProcessor _processor;
    private readonly IFailureCaptureSink _failures;
    private readonly TransactionGroup _group;
    private readonly DocumentGenerationOptions? _documentOptions;
    private readonly List<Wall> _createdWalls = [];
    private bool _finished;
    private readonly List<string> _warnings = [];
    private readonly Dictionary<string, BuildingLevel> _levels = new(StringComparer.Ordinal);

    public LiveModelBuildDocument(Document doc, RevitFailureProcessor processor, IFailureCaptureSink failures, DocumentGenerationOptions? documentOptions)
    {
        _doc = doc;
        _processor = processor;
        _failures = failures;
        _documentOptions = documentOptions;
        _group = new TransactionGroup(doc, "Reviteer model build");
        if (_group.Start() != TransactionStatus.Started) throw new InvalidOperationException("Could not start model transaction group.");
    }

    public RevitBuildPassSummary ExecutePass(PlannedModelPass pass, IDictionary<string, long> ids, CancellationToken cancellationToken)
    {
        var watch = Stopwatch.StartNew();
        var before = _failures.GetRecords().Count;
        _warnings.Clear();
        using var tx = new Transaction(_doc, "Reviteer " + pass.Pass);
        if (tx.Start() != TransactionStatus.Started) throw new InvalidOperationException($"Could not start {pass.Pass} transaction.");
        _processor.ResetPassCount();
        var options = tx.GetFailureHandlingOptions();
        new RevitFailuresPreprocessor(_processor).ConfigureFailureHandling(options);
        tx.SetFailureHandlingOptions(options);
        try
        {
            foreach (var item in pass.Elements)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (key, element) = Create(item, ids);
                ids.Add(key, element.Id.Value);
            }
            var status = tx.Commit();
            if (status != TransactionStatus.Committed) throw new InvalidOperationException($"{pass.Pass} transaction rolled back ({status}).");
            var records = _failures.GetRecords().Skip(before).ToArray();
            return new(pass.Pass.ToString(), pass.Elements.Count, watch.ElapsedMilliseconds,
                records.Where(x => x.Severity == RevitFailureSeverity.Warning).Select(x => x.Description).Concat(_warnings).ToArray(),
                records.Where(x => x.Disposition == FailureDisposition.RolledBack).Select(x => x.Description).ToArray());
        }
        catch (OperationCanceledException)
        {
            if (tx.GetStatus() == TransactionStatus.Started) tx.RollBack();
            throw;
        }
        catch (Exception ex)
        {
            if (tx.GetStatus() == TransactionStatus.Started) tx.RollBack();
            var records = _failures.GetRecords().Skip(before).ToArray();
            return new(pass.Pass.ToString(), 0, watch.ElapsedMilliseconds,
                records.Where(x => x.Severity == RevitFailureSeverity.Warning).Select(x => x.Description).Concat(_warnings).ToArray(),
                records.Where(x => x.Disposition == FailureDisposition.RolledBack).Select(x => x.Description).Append(ex.Message).ToArray());
        }
    }

    private (string, Element) Create(object item, IDictionary<string, long> ids)
    {
        switch (item)
        {
            case BuildingLevel x:
                var level = Level.Create(_doc, Feet(x.ElevationMm)); level.Name = x.Name; _levels.Add(x.Id, x); return (x.Id, level);
            case GridLine x:
                var grid = Grid.Create(_doc, Line.CreateBound(Point(x.Start), Point(x.End))); grid.Name = x.Name; return (x.Id, grid);
            case WallElement x:
                var wallTypes = new FilteredElementCollector(_doc).OfClass(typeof(WallType)).Cast<WallType>()
                    .Where(t => t.Kind == WallKind.Basic).OrderBy(t => t.FamilyName, StringComparer.Ordinal).ThenBy(t => t.Name, StringComparer.Ordinal).ToArray();
                WallType? wallType;
                if (x.SourceTypeName is not null && x.TypeName is not null)
                {
                    wallType = wallTypes.FirstOrDefault(t => string.Equals(t.Name, x.TypeName, StringComparison.OrdinalIgnoreCase));
                    if (wallType is null)
                    {
                        var sourceType = wallTypes.FirstOrDefault(t => string.Equals(t.Name, x.SourceTypeName, StringComparison.OrdinalIgnoreCase) || string.Equals($"{t.FamilyName}: {t.Name}", x.SourceTypeName, StringComparison.OrdinalIgnoreCase))
                            ?? throw new InvalidOperationException($"Wall type {x.SourceTypeName} is unavailable.");
                        wallType = (WallType)sourceType.Duplicate(x.TypeName);
                        var structure = wallType.GetCompoundStructure() ?? throw new InvalidOperationException("Wall type has no editable compound structure.");
                        var layers = structure.GetLayers();
                        var index = Enumerable.Range(0, layers.Count).OrderByDescending(i => layers[i].Width).First();
                        var width = layers[index].Width + Feet(x.ThicknessMm) - wallType.Width;
                        if (width <= 0) throw new InvalidOperationException("Requested wall thickness is too small for its other layers.");
                        structure.SetLayerWidth(index, width);
                        wallType.SetCompoundStructure(structure);
                    }
                }
                else wallType = x.TypeName is null ? wallTypes.FirstOrDefault(t => Math.Abs(t.Width - Feet(x.ThicknessMm)) < 0.001) : wallTypes.FirstOrDefault(t => string.Equals(t.Name, x.TypeName, StringComparison.OrdinalIgnoreCase) || string.Equals($"{t.FamilyName}: {t.Name}", x.TypeName, StringComparison.OrdinalIgnoreCase));
                if (wallType is null && x.TypeName is not null) throw new InvalidOperationException($"Wall type {x.TypeName} is unavailable.");
                if (wallType is null) { wallType = wallTypes.FirstOrDefault() ?? throw new InvalidOperationException("No compatible wall type in template."); _warnings.Add($"Wall {x.Id}: using fallback type {wallType.Name}; thickness may differ."); }
                var wall = Wall.Create(_doc, Line.CreateBound(Point(x.Start), Point(x.End)), wallType.Id, Id(ids, x.LevelId), Feet(x.HeightMm), 0, false, false);
                var wallPlan = LevelConstraintPlanner.Create(_levels, x.LevelId, x.TopLevelId, x.HeightMm);
                SetLevel(wall, BuiltInParameter.WALL_BASE_CONSTRAINT, wallPlan.BaseLevelId, ids);
                SetLevel(wall, BuiltInParameter.WALL_HEIGHT_TYPE, wallPlan.TopLevelId, ids);
                SetRequiredLength(wall, BuiltInParameter.WALL_BASE_OFFSET, wallPlan.BaseOffsetMm);
                SetRequiredLength(wall, BuiltInParameter.WALL_TOP_OFFSET, wallPlan.TopOffsetMm);
                _createdWalls.Add(wall);
                return (x.Id, wall);
            case FloorSlab x:
                var floorTypes = new FilteredElementCollector(_doc).OfClass(typeof(FloorType)).Cast<FloorType>()
                    .OrderBy(t => t.FamilyName, StringComparer.Ordinal).ThenBy(t => t.Name, StringComparer.Ordinal).ToArray();
                var floorType = x.FamilyName is null ? floorTypes.FirstOrDefault(t => Matches(t, BuiltInParameter.FLOOR_ATTR_THICKNESS_PARAM, "Thickness", x.ThicknessMm)) : floorTypes.FirstOrDefault(t => string.Equals(t.Name, x.FamilyName, StringComparison.OrdinalIgnoreCase) || string.Equals($"{t.FamilyName}: {t.Name}", x.FamilyName, StringComparison.OrdinalIgnoreCase));
                if (floorType is null && x.FamilyName is not null) throw new InvalidOperationException($"Floor type {x.FamilyName} is unavailable.");
                if (floorType is null) { floorType = floorTypes.FirstOrDefault() ?? throw new InvalidOperationException("No floor type in template."); _warnings.Add($"Floor {x.Id}: using fallback type {floorType.Name}; thickness may differ."); }
                var floor = Floor.Create(_doc, [Loop(x.Boundary)], floorType.Id, Id(ids, x.LevelId));
                SetLength(floor, BuiltInParameter.FLOOR_HEIGHTABOVELEVEL_PARAM, "Height Offset From Level", x.HeightOffsetMm, x.Id); return (x.Id, floor);
            case ColumnElement x:
                var column = Symbol(BuiltInCategory.OST_Columns, x.WidthMm, x.DepthMm, x.Id, x.FamilyName);
                var instance = _doc.Create.NewFamilyInstance(Point(x.Position), column, (Level)_doc.GetElement(Id(ids, x.LevelId)), StructuralType.NonStructural);
                var columnPlan = LevelConstraintPlanner.Create(_levels, x.LevelId, x.TopLevelId, x.HeightMm);
                SetLevel(instance, BuiltInParameter.FAMILY_BASE_LEVEL_PARAM, columnPlan.BaseLevelId, ids);
                SetLevel(instance, BuiltInParameter.FAMILY_TOP_LEVEL_PARAM, columnPlan.TopLevelId, ids);
                SetRequiredLength(instance, BuiltInParameter.FAMILY_BASE_LEVEL_OFFSET_PARAM, columnPlan.BaseOffsetMm);
                SetRequiredLength(instance, BuiltInParameter.FAMILY_TOP_LEVEL_OFFSET_PARAM, columnPlan.TopOffsetMm);
                ElementTransformUtils.RotateElement(_doc, instance.Id, Line.CreateBound(Point(x.Position), Point(x.Position) + XYZ.BasisZ), x.RotationDeg * Math.PI / 180);
                return (x.Id, instance);
            case OpeningElement x:
                var host = (Wall)_doc.GetElement(Id(ids, x.WallId));
                var symbol = Symbol(x.Kind == OpeningKind.Door ? BuiltInCategory.OST_Doors : BuiltInCategory.OST_Windows, x.WidthMm, x.HeightMm, x.Id, x.FamilyName);
                var z = ((Level)_doc.GetElement(host.LevelId)).Elevation + Feet(x.SillHeightMm);
                var opening = _doc.Create.NewFamilyInstance(new XYZ(Feet(x.Position.X), Feet(x.Position.Y), z), symbol, host, StructuralType.NonStructural);
                if (x.Kind == OpeningKind.Window) SetLength(opening, BuiltInParameter.INSTANCE_SILL_HEIGHT_PARAM, "Sill Height", x.SillHeightMm, x.Id);
                return (x.Id, opening);
            case RoomElement x:
                var p = x.Boundary; if (p.Count < 3) throw new InvalidOperationException($"Room {x.Id} has no boundary.");
                var location = InteriorPoint(p);
                var room = _doc.Create.NewRoom((Level)_doc.GetElement(Id(ids, x.LevelId)), new UV(Feet(location.X), Feet(location.Y)));
                _doc.Regenerate();
                if (room is null) throw new InvalidOperationException($"Room {x.Id} could not be created.");
                if (room.Area <= 0)
                {
                    using var boundaryTransaction = new SubTransaction(_doc);
                    boundaryTransaction.Start();
                    try
                    {
                        AddRoomBoundaries((Level)_doc.GetElement(Id(ids, x.LevelId)), p);
                        _doc.Regenerate();
                        boundaryTransaction.Commit();
                    }
                    catch (Exception ex)
                    {
                        if (boundaryTransaction.GetStatus() == TransactionStatus.Started) boundaryTransaction.RollBack();
                        _warnings.Add($"Room {x.Id}: could not create separation lines: {ex.Message}");
                    }
                    if (room.Area <= 0) _warnings.Add($"Room {x.Id} remains unenclosed after adding separation lines.");
                }
                if (!string.IsNullOrWhiteSpace(x.Name)) room.Name = x.Name;
                room.Number = x.Id;
                return (x.Id, room);
            default: throw new InvalidOperationException("Unsupported model element.");
        }
    }

    private static void SetLevel(Element element, BuiltInParameter parameter, string levelId, IDictionary<string, long> ids)
    {
        var value = element.get_Parameter(parameter);
        if (value is null || value.IsReadOnly || !value.Set(Id(ids, levelId)))
            throw new InvalidOperationException($"Element {element.Id}: could not set level constraint {parameter}.");
    }
    private static void SetRequiredLength(Element element, BuiltInParameter parameter, double millimetres)
    {
        var value = element.get_Parameter(parameter);
        if (value is null || value.IsReadOnly || !value.Set(Feet(millimetres)))
            throw new InvalidOperationException($"Element {element.Id}: could not set offset {parameter}.");
    }

    private FamilySymbol Symbol(BuiltInCategory category, double width, double height, string id, string? familyName = null)
    {
        var symbols = new FilteredElementCollector(_doc).OfCategory(category).OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>()
            .OrderBy(s => s.FamilyName, StringComparer.Ordinal).ThenBy(s => s.Name, StringComparer.Ordinal).ToArray();
        var widthParam = category == BuiltInCategory.OST_Doors ? BuiltInParameter.DOOR_WIDTH : category == BuiltInCategory.OST_Windows ? BuiltInParameter.WINDOW_WIDTH : BuiltInParameter.FAMILY_WIDTH_PARAM;
        var heightParam = category == BuiltInCategory.OST_Doors ? BuiltInParameter.DOOR_HEIGHT : category == BuiltInCategory.OST_Windows ? BuiltInParameter.WINDOW_HEIGHT : BuiltInParameter.FAMILY_HEIGHT_PARAM;
        var secondName = category == BuiltInCategory.OST_Columns ? "Depth" : "Height";
        var symbol = familyName is null ? symbols.FirstOrDefault(s => Matches(s, widthParam, "Width", width) && Matches(s, heightParam, secondName, height)) : symbols.FirstOrDefault(s => string.Equals(s.Name, familyName, StringComparison.OrdinalIgnoreCase) || string.Equals($"{s.FamilyName}: {s.Name}", familyName, StringComparison.OrdinalIgnoreCase));
        if (symbol is null && familyName is not null) throw new InvalidOperationException($"Family {familyName} is unavailable for {id}.");
        if (symbol is null)
        {
            symbol = symbols.FirstOrDefault() ?? throw new InvalidOperationException($"No compatible {category} family in template.");
            _warnings.Add($"Element {id}: using fallback family {symbol.FamilyName}: {symbol.Name}; dimensions may differ.");
        }
        if (!symbol.IsActive) symbol.Activate();
        return symbol;
    }
    private static Parameter? Parameter(Element element, BuiltInParameter builtin, string name)
        => element.get_Parameter(builtin) ?? element.Parameters.Cast<Parameter>().FirstOrDefault(p => string.Equals(p.Definition?.Name, name, StringComparison.OrdinalIgnoreCase));
    private static bool Matches(Element element, BuiltInParameter builtin, string name, double mm)
        => Parameter(element, builtin, name) is { StorageType: StorageType.Double } p && Math.Abs(p.AsDouble() - Feet(mm)) < 0.001;
    private void SetLength(Element element, BuiltInParameter builtin, string name, double mm, string id)
    {
        var parameter = Parameter(element, builtin, name);
        if (parameter is null || parameter.IsReadOnly || parameter.StorageType != StorageType.Double || !parameter.Set(Feet(mm)))
            _warnings.Add($"Element {id}: {name} parameter unavailable or read-only.");
    }
    private void AddRoomBoundaries(Level level, IReadOnlyList<Point2> points)
    {
        var view = new FilteredElementCollector(_doc).OfClass(typeof(ViewPlan)).Cast<ViewPlan>()
            .Where(v => !v.IsTemplate && v.GenLevel?.Id == level.Id && v.ViewType == ViewType.FloorPlan)
            .OrderBy(v => v.Id.Value).FirstOrDefault();
        if (view is null)
        {
            var family = new FilteredElementCollector(_doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>()
                .Where(t => t.ViewFamily == ViewFamily.FloorPlan).OrderBy(t => t.Id.Value).FirstOrDefault()
                ?? throw new InvalidOperationException("No floor plan view type in template.");
            view = ViewPlan.Create(_doc, family.Id, level.Id);
        }
        var curves = new CurveArray();
        var count = points.Count > 1 && points[0] == points[^1] ? points.Count - 1 : points.Count;
        for (var i = 0; i < count; i++)
        {
            var a = points[i]; var b = points[(i + 1) % count];
            curves.Append(Line.CreateBound(new XYZ(Feet(a.X), Feet(a.Y), level.Elevation), new XYZ(Feet(b.X), Feet(b.Y), level.Elevation)));
        }
        var plane = SketchPlane.Create(_doc, Plane.CreateByNormalAndOrigin(XYZ.BasisZ, new XYZ(0, 0, level.Elevation)));
        _doc.Create.NewRoomBoundaryLines(plane, curves, view);
    }
    private static double Feet(double mm) => mm / 304.8;
    private static XYZ Point(Point2 p) => new(Feet(p.X), Feet(p.Y), 0);
    private static Point2 InteriorPoint(IReadOnlyList<Point2> polygon)
    {
        var ys = polygon.Select(p => p.Y).Distinct().Order().ToArray();
        for (var i = 1; i < ys.Length; i++)
        {
            var y = (ys[i - 1] + ys[i]) / 2;
            var intersections = new List<double>();
            for (var j = 0; j < polygon.Count; j++)
            {
                var a = polygon[j]; var b = polygon[(j + 1) % polygon.Count];
                if ((a.Y > y) != (b.Y > y)) intersections.Add(a.X + (y - a.Y) * (b.X - a.X) / (b.Y - a.Y));
            }
            intersections.Sort();
            if (intersections.Count >= 2) return new Point2((intersections[0] + intersections[1]) / 2, y);
        }
        throw new InvalidOperationException("Room boundary has no interior.");
    }
    private static ElementId Id(IDictionary<string, long> ids, string key) => new(ids[key]);
    private static CurveLoop Loop(IReadOnlyList<Point2> points)
    {
        if (points.Count < 3) throw new InvalidOperationException("A floor requires at least three points.");
        var loop = new CurveLoop();
        for (var i = 0; i < points.Count; i++) loop.Append(Line.CreateBound(Point(points[i]), Point(points[(i + 1) % points.Count])));
        return loop;
    }
    private void CreateRequestedDocuments()
    {
        var options = _documentOptions;
        if (options is null || !(options.GenerateFloorPlans || options.GenerateElevations || options.GenerateSchedules || options.GenerateAnnotations)) return;
        using var tx = new Transaction(_doc, "Reviteer documentation");
        if (tx.Start() != TransactionStatus.Started) throw new InvalidOperationException("Could not start documentation transaction.");
        var levels = new FilteredElementCollector(_doc).OfClass(typeof(Level)).Cast<Level>().OrderBy(x => x.Elevation).ThenBy(x => x.Id.Value).ToArray();
        var planType = new FilteredElementCollector(_doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>().FirstOrDefault(x => x.ViewFamily == ViewFamily.FloorPlan);
        var plans = new List<ViewPlan>();
        if (options.GenerateFloorPlans || options.GenerateElevations || options.GenerateAnnotations)
        {
            if (planType is null) throw new InvalidOperationException("No floor plan view type in template.");
            foreach (var level in levels)
            {
                var plan = new FilteredElementCollector(_doc).OfClass(typeof(ViewPlan)).Cast<ViewPlan>().FirstOrDefault(x => !x.IsTemplate && x.ViewType == ViewType.FloorPlan && x.GenLevel?.Id == level.Id);
                if (plan is null && options.GenerateFloorPlans) plan = ViewPlan.Create(_doc, planType.Id, level.Id);
                if (plan is not null) plans.Add(plan);
            }
            if (plans.Count == 0 && (options.GenerateElevations || options.GenerateAnnotations)) throw new InvalidOperationException("A floor plan is required to create elevations or annotations.");
        }
        if (options.GenerateElevations)
        {
            var type = new FilteredElementCollector(_doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>().FirstOrDefault(x => x.ViewFamily == ViewFamily.Elevation)
                ?? throw new InvalidOperationException("No elevation view type in template.");
            foreach (var plan in plans)
            {
                var marker = ElevationMarker.CreateElevationMarker(_doc, type.Id, XYZ.Zero, 100);
                for (var i = 0; i < 4; i++) marker.CreateElevation(_doc, plan.Id, i);
            }
        }
        if (options.GenerateSchedules) ViewSchedule.CreateSchedule(_doc, new ElementId(BuiltInCategory.OST_Walls));
        if (options.GenerateAnnotations)
        {
            foreach (var wall in _createdWalls)
            {
                var plan = plans.FirstOrDefault(x => x.GenLevel?.Id == wall.LevelId);
                if (plan is null) continue;
                var curve = (wall.Location as LocationCurve)?.Curve;
                if (curve is null) continue;
                IndependentTag.Create(_doc, plan.Id, new Reference(wall), false, TagMode.TM_ADDBY_CATEGORY, TagOrientation.Horizontal, curve.Evaluate(0.5, true));
            }
        }
        if (tx.Commit() != TransactionStatus.Committed) throw new InvalidOperationException("Documentation transaction failed.");
    }
    public void Save(string outputPath)
    {
        CreateRequestedDocuments();
        if (_group.Assimilate() != TransactionStatus.Committed) throw new InvalidOperationException("Model transaction group failed.");
        _finished = true;
        _doc.SaveAs(outputPath);
    }
    public void Dispose()
    {
        if (!_finished && _group.GetStatus() == TransactionStatus.Started) _group.RollBack();
        _group.Dispose();
        _doc.Close(false);
    }
}
#else
using Reviteer.Contracts;
using Reviteer.RevitBridge.Features.ExecutionHost;
namespace Reviteer.RevitBridge.Features.ModelBuilder;

public sealed class RevitModelBuildAdapter : IRevitModelBuildAdapter
{
    public bool IsAvailable => false;
    public IModelBuildDocument Open(IRevitExecutionContext context, BuildRevitModelRequest request)
        => throw new PlatformNotSupportedException("Revit API is unavailable for this build.");
}
#endif
