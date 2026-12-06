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
        return new LiveModelBuildDocument(doc, processor, context.Failures, request.DocumentOptions, request.Model.ProjectInfo, request.Model);
    }
}

internal sealed partial class LiveModelBuildDocument : IModelBuildDocument
{
    private readonly Document _doc;
    private readonly RevitFailureProcessor _processor;
    private readonly IFailureCaptureSink _failures;
    private readonly TransactionGroup _group;
    private readonly DocumentGenerationOptions? _documentOptions;
    private readonly Reviteer.Contracts.ProjectInfo? _projectInfo;
    private readonly SemanticBuildingModel? _model;
    private readonly RevitGeometrySanitizer _sanitizer;
    private readonly List<Wall> _createdWalls = [];
    private readonly List<WallSegmentRecord> _acceptedWalls = [];
    private readonly Dictionary<string, long> _createdElementIds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<(string Key, long ElementId, object Item)>> _passCreatedElements = new(StringComparer.Ordinal);
    private bool _finished;
    private readonly List<string> _warnings = [];
    private readonly RevitTypeLookupHelper _typeLookup;
    private readonly Dictionary<string, double> _levelElevationsFeet = new(StringComparer.Ordinal);
    private List<Level>? _existingLevels;
    private HashSet<string>? _usedLevelNames;
    private HashSet<long>? _claimedLevelIds;
    private HashSet<string>? _usedGridNames;
    private readonly Dictionary<long, ViewPlan> _planByLevelId = [];
    private readonly List<PendingRoom> _pendingRooms = [];

    public LiveModelBuildDocument(Document doc, RevitFailureProcessor processor, IFailureCaptureSink failures, DocumentGenerationOptions? documentOptions, Reviteer.Contracts.ProjectInfo? projectInfo = null, SemanticBuildingModel? model = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (doc.IsFamilyDocument)
        {
            throw new InvalidOperationException("Active Revit document is a family document (.rfa). Open or create a project document (.rvt) before building the model.");
        }

        if (doc.IsReadOnly)
        {
            throw new InvalidOperationException("Active Revit document is read-only and cannot be modified or saved.");
        }

        _doc = doc;
        _processor = processor;
        _failures = failures;
        _documentOptions = documentOptions;
        _projectInfo = projectInfo;
        _model = model;
        _sanitizer = new RevitGeometrySanitizer(doc.Application.ShortCurveTolerance);
        _typeLookup = new RevitTypeLookupHelper(doc, _warnings);
        _group = new TransactionGroup(doc, "Reviteer model build");
        if (_group.Start() != TransactionStatus.Started) throw new InvalidOperationException("Could not start model transaction group.");
    }

    public RevitBuildPassSummary ExecutePass(PlannedModelPass pass, IDictionary<string, long> ids, CancellationToken cancellationToken)
    {
        var watch = Stopwatch.StartNew();
        var before = _failures.GetRecords().Count;
        _warnings.Clear();
        ResetPassNamingCaches();
        if (pass.Pass == ModelBuildPass.Stairs)
        {
            return ExecuteStairsPass(pass, ids, before, watch, cancellationToken);
        }
        using var tx = new Transaction(_doc, "Reviteer " + pass.Pass);
        if (tx.Start() != TransactionStatus.Started) throw new InvalidOperationException($"Could not start {pass.Pass} transaction.");
        _processor.ResetPassCount();
        var options = tx.GetFailureHandlingOptions();
        new RevitFailuresPreprocessor(_processor).ConfigureFailureHandling(options);
        tx.SetFailureHandlingOptions(options);
        try
        {
            _typeLookup.PreActivateSymbolsForPass(pass.Pass, pass.Elements);

            var passCreated = new List<(string Key, long ElementId, object Item)>();
            foreach (var item in pass.Elements)
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var sub = new SubTransaction(_doc);
                if (sub.Start() != TransactionStatus.Started)
                {
                    _warnings.Add(ElementNameResolver.FormatPassSkip(pass.Pass, item, "Could not start sub-transaction."));
                    continue;
                }

                try
                {
                    if (Create(item, ids) is { } created)
                    {
                        var subStatus = sub.Commit();
                        if (subStatus == TransactionStatus.Committed)
                        {
                            ids.Add(created.Key, created.Element.Id.Value);
                            _createdElementIds[created.Key] = created.Element.Id.Value;
                            passCreated.Add((created.Key, created.Element.Id.Value, item));
                        }
                        else
                        {
                            _warnings.Add(ElementNameResolver.FormatPassSkip(pass.Pass, item, $"Sub-transaction ended with status {subStatus}."));
                        }
                    }
                    else if (sub.GetStatus() == TransactionStatus.Started)
                    {
                        sub.RollBack();
                    }
                }
                catch (OperationCanceledException)
                {
                    if (sub.GetStatus() == TransactionStatus.Started) sub.RollBack();
                    throw;
                }
                catch (Exception ex)
                {
                    if (sub.GetStatus() == TransactionStatus.Started) sub.RollBack();
                    _warnings.Add(ElementNameResolver.FormatPassSkip(pass.Pass, item, ex.Message));
                }
            }

            if (pass.Pass == ModelBuildPass.Rooms) FinalizeRooms();
            var status = tx.Commit();
            if (status != TransactionStatus.Committed) throw new InvalidOperationException($"{pass.Pass} transaction rolled back ({status}).");
            var createdCount = ReconcilePassElements(pass.Pass, passCreated, ids, _warnings);
            _passCreatedElements[pass.Pass.ToString()] = passCreated;
            var records = _failures.GetRecords().Skip(before).ToArray();
            var passErrors = BuildWarningAggregator.AggregateErrors(
                records.Where(x => x.Disposition == FailureDisposition.RolledBack).Select(x => x.Description));
            var plannedCount = pass.Elements.Count;
            var skippedCount = Math.Max(0, plannedCount - createdCount);
            return new(pass.Pass.ToString(), createdCount, watch.ElapsedMilliseconds, CollectPassWarnings(records), passErrors, plannedCount, skippedCount);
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
            var passErrors = BuildWarningAggregator.AggregateErrors(
                records.Where(x => x.Disposition == FailureDisposition.RolledBack).Select(x => x.Description).Append(ex.Message));
            return new(pass.Pass.ToString(), 0, watch.ElapsedMilliseconds, CollectPassWarnings(records), passErrors, pass.Elements.Count, pass.Elements.Count);
        }
    }

    private RevitBuildPassSummary ExecuteStairsPass(PlannedModelPass pass, IDictionary<string, long> ids, int before, Stopwatch watch, CancellationToken cancellationToken)
    {
        _processor.ResetPassCount();
        var passCreated = new List<(string Key, long ElementId, object Item)>();
        foreach (var item in pass.Elements)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (Create(item, ids) is { } created)
                {
                    ids.Add(created.Key, created.Element.Id.Value);
                    _createdElementIds[created.Key] = created.Element.Id.Value;
                    passCreated.Add((created.Key, created.Element.Id.Value, item));
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _warnings.Add(ElementNameResolver.FormatPassSkip(pass.Pass, item, ex.Message));
            }
        }

        var createdCount = ReconcilePassElements(pass.Pass, passCreated, ids, _warnings);
        _passCreatedElements[pass.Pass.ToString()] = passCreated;
        var records = _failures.GetRecords().Skip(before).ToArray();
        var passErrors = BuildWarningAggregator.AggregateErrors(
            records.Where(x => x.Disposition == FailureDisposition.RolledBack).Select(x => x.Description));
        var plannedCount = pass.Elements.Count;
        var skippedCount = Math.Max(0, plannedCount - createdCount);
        return new(pass.Pass.ToString(), createdCount, watch.ElapsedMilliseconds, CollectPassWarnings(records), passErrors, plannedCount, skippedCount);
    }

    private int ReconcilePassElements(
        ModelBuildPass pass,
        List<(string Key, long ElementId, object Item)> passCreated,
        IDictionary<string, long> ids,
        IList<string> warnings)
    {
        for (var i = passCreated.Count - 1; i >= 0; i--)
        {
            var (key, elementId, item) = passCreated[i];
            var element = _doc.GetElement(new ElementId(elementId));
            if (element is { IsValidObject: true })
            {
                continue;
            }

            passCreated.RemoveAt(i);
            ids.Remove(key);
            _createdElementIds.Remove(key);
            if (pass == ModelBuildPass.Walls)
            {
                _createdWalls.RemoveAll(w => !w.IsValidObject || w.Id.Value == elementId);
            }
            warnings.Add(ElementNameResolver.FormatPassSkip(pass, item, "Element did not survive Revit commit."));
        }
        return passCreated.Count;
    }

    public void ReconcileCommittedPasses(IList<RevitBuildPassSummary> passes, IDictionary<string, long> ids, IList<string> warnings)
    {
        for (var i = 0; i < passes.Count; i++)
        {
            var pass = passes[i];
            if (!_passCreatedElements.TryGetValue(pass.PassName, out var passCreated)
                || !Enum.TryParse<ModelBuildPass>(pass.PassName, out var passEnum))
            {
                continue;
            }

            var surviving = ReconcilePassElements(passEnum, passCreated, ids, warnings);
            if (surviving != pass.CreatedCount)
            {
                var skipped = Math.Max(0, pass.PlannedCount - surviving);
                passes[i] = pass with { CreatedCount = surviving, SkippedCount = skipped };
            }
        }
    }

    public IReadOnlyList<string> PreflightRequiredCategories(SemanticBuildingModel model)
        => _typeLookup.PreflightRequiredCategories(model);

    public void Save(string outputPath) => Save(outputPath, overwriteExisting: false);

    public void Save(string outputPath, bool overwriteExisting)
    {
        if (_doc.IsFamilyDocument)
        {
            throw new InvalidOperationException("Cannot save a family document as a project (.rvt) model.");
        }

        if (_doc.IsReadOnly)
        {
            throw new InvalidOperationException("Active Revit document is read-only and cannot be saved.");
        }

        var fullOutputPath = Path.GetFullPath(outputPath);
        if (!overwriteExisting && File.Exists(fullOutputPath))
        {
            throw new InvalidOperationException($"OUTPUT_FILE_EXISTS: Refusing to overwrite existing Revit file '{fullOutputPath}'.");
        }

        RevitSharedCoordinatesHelper.ApplySharedCoordinates(_doc, _projectInfo, _warnings);
        var docOptions = _documentOptions ?? new DocumentGenerationOptions(
            GenerateFloorPlans: true,
            GenerateElevations: false,
            GenerateSchedules: false,
            GenerateAnnotations: false,
            GenerateRoofPlan: false,
            GenerateSections: 0);
        RevitDocumentationHelper.CreateRequestedDocuments(_doc, docOptions, _createdWalls, _warnings, _model, _createdElementIds);
        RevitDocumentationHelper.EnsureFittedIsometricStartingView(_doc, _warnings);
        if (_group.Assimilate() != TransactionStatus.Committed) throw new InvalidOperationException("Model transaction group failed.");
        _finished = true;

        var parentDir = Path.GetDirectoryName(fullOutputPath);
        if (!string.IsNullOrWhiteSpace(parentDir))
        {
            Directory.CreateDirectory(parentDir);
        }

        if (!string.IsNullOrWhiteSpace(_doc.PathName)
            && string.Equals(Path.GetFullPath(_doc.PathName), fullOutputPath, StringComparison.OrdinalIgnoreCase))
        {
            _doc.Save();
        }
        else
        {
            _doc.SaveAs(fullOutputPath, new SaveAsOptions { OverwriteExistingFile = overwriteExisting, Compact = true });
        }
    }

    public void Dispose()
    {
        if (!_finished && _group.GetStatus() == TransactionStatus.Started) _group.RollBack();
        _group.Dispose();
        if (_doc.IsValidObject) _doc.Close(false);
    }

    private IReadOnlyList<string> CollectPassWarnings(FailureEventRecord[] records)
    {
        var failureWarnings = records
            .Where(x => x.Severity == RevitFailureSeverity.Warning || x.Disposition == FailureDisposition.ResolvedError)
            .Select(x => x.Disposition switch
            {
                FailureDisposition.ResolvedError => $"[Revit Resolved] {x.Description} ({x.ResolutionCaption ?? "auto-resolved"})",
                FailureDisposition.DeletedWarning => $"[Revit Suppressed] {x.Description}",
                _ => x.Description
            });
        return BuildWarningAggregator.Aggregate(failureWarnings.Concat(_warnings));
    }

    private void ResetPassNamingCaches()
    {
        _existingLevels = null;
        _usedLevelNames = null;
        _claimedLevelIds = null;
        _usedGridNames = null;
        _planByLevelId.Clear();
        _pendingRooms.Clear();
        _typeLookup.ResetPassCaches();
    }

    private (string Key, Element Element)? Create(object item, IDictionary<string, long> ids) => item switch
    {
        BuildingLevel level => CreateLevelItem(level),
        GridLine grid => CreateGridItem(grid),
        WallElement wall => CreateWallItem(wall, ids),
        FloorSlab floor => CreateFloorItem(floor, ids),
        RoofElement roof => CreateRoofItem(roof, ids),
        ShaftOpeningElement shaft => CreateShaftItem(shaft, ids),
        StairElement stair => CreateStairItem(stair, ids),
        ColumnElement column => CreateColumnItem(column, ids),
        OpeningElement opening => CreateOpeningItem(opening, ids),
        RoomElement room => CreateRoomItem(room, ids),
        TextNoteElement textNote => CreateTextNoteItem(textNote, ids),
        _ => throw new InvalidOperationException("Unsupported model element.")
    };

    private bool TryGetLevel(IDictionary<string, long> ids, string levelId, ModelBuildPass pass, string elementId, out Level level)
    {
        if (TryGetLevelElement(ids, levelId, out level))
        {
            return true;
        }

        _warnings.Add($"[{pass}] Skipped {elementId}: Level '{levelId}' was not created.");
        return false;
    }

    private bool TryGetLevelElement(IDictionary<string, long> ids, string levelId, out Level level)
    {
        if (ids.TryGetValue(levelId, out var rawId)
            && _doc.GetElement(new ElementId(rawId)) is Level found
            && found.IsValidObject)
        {
            level = found;
            return true;
        }

        level = null!;
        return false;
    }

    private static XYZ ToXyz(SanitizedPoint3Feet pt) => new(pt.X, pt.Y, pt.Z);

    private static CurveLoop BuildCurveLoop(IReadOnlyList<SanitizedPoint3Feet> vertices)
    {
        var loop = new CurveLoop();
        for (var i = 0; i < vertices.Count; i++)
        {
            loop.Append(Line.CreateBound(ToXyz(vertices[i]), ToXyz(vertices[(i + 1) % vertices.Count])));
        }

        return loop;
    }

    private static CurveArray BuildCurveArray(IEnumerable<IReadOnlyList<SanitizedPoint3Feet>> loops)
    {
        var array = new CurveArray();
        foreach (var vertices in loops)
        {
            for (var i = 0; i < vertices.Count; i++)
            {
                array.Append(Line.CreateBound(ToXyz(vertices[i]), ToXyz(vertices[(i + 1) % vertices.Count])));
            }
        }

        return array;
    }

    private static SanitizedPoint3Feet InteriorPointFeet(IReadOnlyList<SanitizedPoint3Feet> polygon)
    {
        var ys = polygon.Select(p => p.Y).Distinct().Order().ToArray();
        for (var i = 1; i < ys.Length; i++)
        {
            var y = (ys[i - 1] + ys[i]) / 2;
            var intersections = new List<double>();
            for (var j = 0; j < polygon.Count; j++)
            {
                var a = polygon[j];
                var b = polygon[(j + 1) % polygon.Count];
                if ((a.Y > y) != (b.Y > y))
                {
                    intersections.Add(a.X + (y - a.Y) * (b.X - a.X) / (b.Y - a.Y));
                }
            }

            intersections.Sort();
            if (intersections.Count >= 2)
            {
                return new SanitizedPoint3Feet((intersections[0] + intersections[1]) / 2, y, 0);
            }
        }

        throw new InvalidOperationException("Room boundary has no interior.");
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
