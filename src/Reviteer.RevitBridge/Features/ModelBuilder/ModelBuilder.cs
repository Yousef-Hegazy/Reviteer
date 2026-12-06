using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Reviteer.Contracts;
using Reviteer.RevitBridge.Features.ExecutionHost;

namespace Reviteer.RevitBridge.Features.ModelBuilder;

public enum ModelBuildPass { Levels, Grids, Walls, Columns, Floors, Roofs, Shafts, Stairs, Openings, Rooms, TextNotes }
public sealed record PlannedModelPass(ModelBuildPass Pass, IReadOnlyList<object> Elements);

/// <summary>Runs on Revit's UI thread. Each pass must commit or roll back atomically.</summary>
public interface IModelBuildDocument : IDisposable
{
    IReadOnlyList<string> PreflightRequiredCategories(SemanticBuildingModel model) => [];
    RevitBuildPassSummary ExecutePass(PlannedModelPass pass, IDictionary<string, long> elementIds, CancellationToken cancellationToken);
    void ReconcileCommittedPasses(IList<RevitBuildPassSummary> passes, IDictionary<string, long> elementIds, IList<string> warnings) { }
    (string? Family, string? Type) ReadFamilyAndType(long id) => (null, null);
    IReadOnlySet<long>? VerifySavedElements(string outputPath, IEnumerable<long> ids) => null;
    void Save(string outputPath) => Save(outputPath, overwriteExisting: false);
    void Save(string outputPath, bool overwriteExisting) => Save(outputPath);
}

public interface IRevitModelBuildAdapter
{
    bool IsAvailable => true;
    IModelBuildDocument Open(IRevitExecutionContext context, BuildRevitModelRequest request);
}

public sealed class ModelBuildJobLedger
{
    private const int MaxRetainedJobs = 64;
    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly Queue<string> _order = new();

    public ModelBuildJobLedger() : this(new BuildActivity())
    {
    }

    public ModelBuildJobLedger(BuildActivity activity) => Activity = activity;

    /// <summary>Shared build-progress/cancel state, also read by the heartbeat and cancel handlers.</summary>
    public BuildActivity Activity { get; }

    private sealed class Entry(string outputRvtPath)
    {
        public string OutputRvtPath { get; } = outputRvtPath;
        public Task<BuildRevitModelResponse>? Task { get; set; }
        public int State; // 0 = running, 1 = succeeded, 2 = failed
        public int ExecutionActive; // 1 while the work item is on Revit's UI thread, even if the caller gave up
    }

    public Task<BuildRevitModelResponse> GetOrStart(
        string? jobId,
        string outputRvtPath,
        Func<Task<BuildRevitModelResponse>> startFactory)
    {
        if (string.IsNullOrWhiteSpace(jobId))
        {
            return Activity.IsBuilding ? Task.FromResult(InProgressResponse()) : startFactory();
        }

        lock (_gate)
        {
            if (_entries.TryGetValue(jobId, out var existing))
            {
                if (!string.Equals(existing.OutputRvtPath, outputRvtPath, StringComparison.OrdinalIgnoreCase))
                {
                    throw new ArgumentException($"JobId '{jobId}' is already bound to a different output RVT path.");
                }

                if (Volatile.Read(ref existing.State) != 2 && existing.Task is not null)
                {
                    return existing.Task;
                }

                // The caller gave up (timeout) but Revit is still building into the same file.
                if (Volatile.Read(ref existing.ExecutionActive) != 0)
                {
                    return Task.FromResult(InProgressResponse());
                }

                _entries.Remove(jobId);
            }

            if (Activity.IsBuilding)
            {
                return Task.FromResult(InProgressResponse());
            }

            var entry = new Entry(outputRvtPath);
            entry.Task = RunTrackedAsync(entry, startFactory);
            _entries[jobId] = entry;
            _order.Enqueue(jobId);
            while (_entries.Count > MaxRetainedJobs && _order.Count > 0)
            {
                var oldest = _order.Dequeue();
                if (!string.Equals(oldest, jobId, StringComparison.Ordinal)
                    && _entries.TryGetValue(oldest, out var oldestEntry)
                    && oldestEntry.Task?.IsCompleted == true)
                {
                    _entries.Remove(oldest);
                }
            }

            return entry.Task;
        }
    }

    /// <summary>Marks the work item for <paramref name="jobId"/> as running/finished on Revit's UI thread.</summary>
    public void MarkExecution(string? jobId, bool active)
    {
        if (string.IsNullOrWhiteSpace(jobId))
        {
            return;
        }

        lock (_gate)
        {
            if (_entries.TryGetValue(jobId, out var entry))
            {
                Volatile.Write(ref entry.ExecutionActive, active ? 1 : 0);
            }
        }
    }

    public const string InProgressError = "BUILD_IN_PROGRESS: A Revit build is already running. Wait for it to finish or cancel it before retrying.";

    private static BuildRevitModelResponse InProgressResponse() =>
        new(false, null, [], [], [InProgressError], 0);

    private static async Task<BuildRevitModelResponse> RunTrackedAsync(
        Entry entry,
        Func<Task<BuildRevitModelResponse>> startFactory)
    {
        try
        {
            var response = await startFactory().ConfigureAwait(false);
            Volatile.Write(ref entry.State, response.Succeeded ? 1 : 2);
            return response;
        }
        catch
        {
            Volatile.Write(ref entry.State, 2);
            throw;
        }
    }
}

public sealed class ModelBuilder
{
    private readonly IRevitCommandDispatcher dispatcher;
    private readonly IRevitModelBuildAdapter adapter;
    private readonly ModelBuildJobLedger ledger;

    public ModelBuilder(IRevitCommandDispatcher dispatcher, IRevitModelBuildAdapter adapter)
        : this(dispatcher, adapter, new ModelBuildJobLedger())
    {
    }

    [ActivatorUtilitiesConstructor]
    public ModelBuilder(IRevitCommandDispatcher dispatcher, IRevitModelBuildAdapter adapter, ModelBuildJobLedger ledger)
    {
        this.dispatcher = dispatcher;
        this.adapter = adapter;
        this.ledger = ledger;
    }

    public Task<BuildRevitModelResponse> BuildAsync(BuildRevitModelRequest request,
        IProgress<RevitBuildPassProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.OutputRvtPath);
        var plan = ModelBuildPlan.Create(request.Model);
        if (!adapter.IsAvailable)
        {
            return Task.FromResult(new BuildRevitModelResponse(false, null, [], [], ["Revit API is unavailable for this build."], 0));
        }

        return ledger.GetOrStart(
            request.JobId,
            request.OutputRvtPath,
            () => dispatcher.EnqueueAsync("buildModel", context => ExecuteTracked(request, context, plan, progress, cancellationToken), cancellationToken));
    }

    private BuildRevitModelResponse ExecuteTracked(BuildRevitModelRequest request, IRevitExecutionContext context,
        IReadOnlyList<PlannedModelPass> plan, IProgress<RevitBuildPassProgress>? progress, CancellationToken callerToken)
    {
        var activity = ledger.Activity;
        var cancelToken = activity.Begin();
        ledger.MarkExecution(request.JobId, true);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(callerToken, cancelToken);
        var watch = Stopwatch.StartNew();
        try
        {
            return Execute(request, () => adapter.Open(context, request), plan, new SyncProgress(p =>
            {
                activity.ReportProgress();
                progress?.Report(p);
            }), linked.Token);
        }
        catch (OperationCanceledException) when (cancelToken.IsCancellationRequested && !callerToken.IsCancellationRequested)
        {
            return new(false, null, [], [], ["BUILD_CANCELLED: The build was cancelled between passes; no RVT was saved."], watch.ElapsedMilliseconds, BuildOutcome.Failed);
        }
        finally
        {
            ledger.MarkExecution(request.JobId, false);
            activity.End();
        }
    }

    /// <summary>
    /// Beams, ramps and ceilings are detected but have no Revit builder yet. Report them as skipped
    /// (planned but never created) so they show up in warnings and the QA skipped count instead of vanishing.
    /// </summary>
    internal static IReadOnlyList<RevitBuildPassSummary> UnsupportedElementPasses(SemanticBuildingModel model)
    {
        var result = new List<RevitBuildPassSummary>();
        void Add(string name, int count)
        {
            if (count > 0)
            {
                result.Add(new(name, 0, 0, [$"[{name}] Skipped {count} detected element(s): {name.ToLowerInvariant()} are not built in Revit yet."], [], count, count));
            }
        }
        Add("Beams", model.Beams?.Count ?? 0);
        Add("Ramps", model.Ramps?.Count ?? 0);
        Add("Ceilings", model.Ceilings?.Count ?? 0);
        return result;
    }

    private sealed class SyncProgress(Action<RevitBuildPassProgress> report) : IProgress<RevitBuildPassProgress>
    {
        public void Report(RevitBuildPassProgress value) => report(value);
    }

    private static BuildRevitModelResponse Execute(BuildRevitModelRequest request, Func<IModelBuildDocument> documentFactory,
        IReadOnlyList<PlannedModelPass> plan, IProgress<RevitBuildPassProgress>? progress, CancellationToken token)
    {
        var watch = Stopwatch.StartNew();
        var passes = new List<RevitBuildPassSummary>();
        var preflightWarnings = Array.Empty<string>();
        try
        {
            using var document = documentFactory();
            preflightWarnings = document.PreflightRequiredCategories(request.Model).ToArray();
            var ids = new Dictionary<string, long>(StringComparer.Ordinal);
            for (var i = 0; i < plan.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                var pass = plan[i];
                progress?.Report(new(pass.Pass.ToString(), i + 1, plan.Count, "started"));
                var rawResult = document.ExecutePass(pass, ids, token);
                var plannedCount = rawResult.PlannedCount > 0 ? rawResult.PlannedCount : pass.Elements.Count;
                var skippedCount = rawResult.SkippedCount > 0 || plannedCount == 0
                    ? rawResult.SkippedCount
                    : Math.Max(0, plannedCount - rawResult.CreatedCount);
                var result = rawResult with { PlannedCount = plannedCount, SkippedCount = skippedCount };
                passes.Add(result);
                if (result.Errors.Count > 0)
                {
                    var aggregatedWarnings = BuildWarningAggregator.Aggregate(preflightWarnings.Concat(passes.SelectMany(p => p.Warnings)));
                    var aggregatedErrors = BuildWarningAggregator.AggregateErrors(result.Errors);
                    return new(false, null, passes, aggregatedWarnings, aggregatedErrors, watch.ElapsedMilliseconds, BuildOutcome.Failed);
                }
                progress?.Report(new(pass.Pass.ToString(), i + 1, plan.Count, "completed"));
            }
            passes.AddRange(UnsupportedElementPasses(request.Model));
            token.ThrowIfCancellationRequested();
            var meaningfulCreated = passes
                .Where(p => p.PassName is nameof(ModelBuildPass.Walls) or nameof(ModelBuildPass.Columns) or nameof(ModelBuildPass.Floors) or nameof(ModelBuildPass.Roofs) or nameof(ModelBuildPass.Shafts) or nameof(ModelBuildPass.Stairs) or nameof(ModelBuildPass.Openings))
                .Sum(p => p.CreatedCount);
            var finalWarnings = BuildWarningAggregator.Aggregate(preflightWarnings.Concat(passes.SelectMany(p => p.Warnings)));
            if (meaningfulCreated == 0)
            {
                var zeroGeometryError = "No meaningful building geometry was created (all planned geometry elements were skipped or missing families).";
                return new(false, null, passes, finalWarnings, [zeroGeometryError], watch.ElapsedMilliseconds, BuildOutcome.Failed);
            }
            document.Save(request.OutputRvtPath, request.OverwriteExisting);
            var postCommitWarnings = new List<string>(finalWarnings);
            document.ReconcileCommittedPasses(passes, ids, postCommitWarnings);
            finalWarnings = BuildWarningAggregator.Aggregate(postCommitWarnings);
            meaningfulCreated = passes
                .Where(p => p.PassName is nameof(ModelBuildPass.Walls) or nameof(ModelBuildPass.Columns) or nameof(ModelBuildPass.Floors) or nameof(ModelBuildPass.Roofs) or nameof(ModelBuildPass.Shafts) or nameof(ModelBuildPass.Stairs) or nameof(ModelBuildPass.Openings))
                .Sum(p => p.CreatedCount);
            if (meaningfulCreated == 0)
            {
                var zeroGeometryError = "No meaningful building geometry survived Revit commit (all planned geometry elements were deleted or skipped).";
                return new(false, null, passes, finalWarnings, [zeroGeometryError], watch.ElapsedMilliseconds, BuildOutcome.Failed);
            }
            var totalSkipped = passes.Sum(p => p.SkippedCount);
            var outcome = totalSkipped > 0 ? BuildOutcome.Partial : BuildOutcome.Usable;
            var evidence = BuildElementEvidence.Capture(plan, ids, document);
            try
            {
                var verified = document.VerifySavedElements(request.OutputRvtPath, ids.Values);
                if (verified is not null)
                {
                    evidence = evidence.Select(row => row.CreatedElementId is long id
                        ? row with { VerifiedInSavedModel = verified.Contains(id) }
                        : row).ToArray();
                    if (ids.Values.Any(id => !verified.Contains(id)))
                    {
                        finalWarnings = BuildWarningAggregator.Aggregate(finalWarnings.Append("Some created elements were missing when the saved RVT was reopened."));
                        outcome = BuildOutcome.Partial;
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                finalWarnings = BuildWarningAggregator.Aggregate(finalWarnings.Append($"Saved RVT verification could not finish: {ex.Message}"));
            }
            return new(true, request.OutputRvtPath, passes, finalWarnings, [], watch.ElapsedMilliseconds, outcome, evidence);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            var aggregatedWarnings = BuildWarningAggregator.Aggregate(preflightWarnings.Concat(passes.SelectMany(p => p.Warnings)));
            var aggregatedErrors = BuildWarningAggregator.AggregateErrors(
                passes.SelectMany(p => p.Errors).Append(ex.Message));
            return new(false, null, passes, aggregatedWarnings, aggregatedErrors, watch.ElapsedMilliseconds, BuildOutcome.Failed);
        }
    }
}

public static class ModelBuildPlan
{
    public static IReadOnlyList<PlannedModelPass> Create(SemanticBuildingModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var allIds = new HashSet<string>(StringComparer.Ordinal);
        var levels = Validate(model.Levels, x => x.Id, allIds);
        var grids = Validate(model.Grids, x => x.Id, allIds);
        var walls = Validate(model.Walls, x => x.Id, allIds);
        var columns = Validate(model.Columns, x => x.Id, allIds);
        var floors = Validate(model.FloorSlabs, x => x.Id, allIds);
        var roofs = Validate(model.Roofs, x => x.Id, allIds);
        var shafts = Validate(model.ShaftOpenings, x => x.Id, allIds);
        var stairs = Validate(model.Stairs, x => x.Id, allIds);
        var openings = Validate(model.Openings, x => x.Id, allIds);
        var rooms = Validate(model.Rooms, x => x.Id, allIds);
        var textNotes = Validate(model.TextNotes, x => x.Id, allIds);
        var levelIds = levels.Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
        var wallIds = walls.Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
        var levelsById = levels.ToDictionary(x => x.Id, StringComparer.Ordinal);
        foreach (var wall in walls)
        {
            if (wall.TopLevelId is not null && !levelIds.Contains(wall.TopLevelId))
                throw new ArgumentException($"Unknown level '{wall.TopLevelId}'.", nameof(model));
        }
        foreach (var column in columns)
        {
            if (column.TopLevelId is not null && !levelIds.Contains(column.TopLevelId))
                throw new ArgumentException($"Unknown level '{column.TopLevelId}'.", nameof(model));
        }
        foreach (var shaft in shafts)
        {
            if (shaft.TopLevelId is not null && !levelIds.Contains(shaft.TopLevelId))
                throw new ArgumentException($"Unknown level '{shaft.TopLevelId}'.", nameof(model));
        }
        foreach (var stair in stairs)
        {
            if (stair.TopLevelId is not null && !levelIds.Contains(stair.TopLevelId))
                throw new ArgumentException($"Unknown level '{stair.TopLevelId}'.", nameof(model));
        }
        foreach (var id in walls.Select(x => x.LevelId).Concat(columns.Select(x => x.LevelId))
                     .Concat(floors.Select(x => x.LevelId)).Concat(roofs.Select(x => x.LevelId))
                     .Concat(shafts.Select(x => x.LevelId)).Concat(stairs.Select(x => x.LevelId))
                     .Concat(rooms.Select(x => x.LevelId))
                     .Concat(textNotes.Select(x => x.LevelId)))
            if (!levelIds.Contains(id)) throw new ArgumentException($"Unknown level '{id}'.", nameof(model));
        foreach (var opening in openings)
            if (!wallIds.Contains(opening.WallId)) throw new ArgumentException($"Unknown wall '{opening.WallId}'.", nameof(model));
        return [Pass(ModelBuildPass.Levels, levels), Pass(ModelBuildPass.Grids, grids), Pass(ModelBuildPass.Walls, walls),
            Pass(ModelBuildPass.Columns, columns), Pass(ModelBuildPass.Floors, floors), Pass(ModelBuildPass.Roofs, roofs),
            Pass(ModelBuildPass.Shafts, shafts), Pass(ModelBuildPass.Stairs, stairs), Pass(ModelBuildPass.Openings, openings),
            Pass(ModelBuildPass.Rooms, rooms), Pass(ModelBuildPass.TextNotes, textNotes)];
    }

    private static T[] Validate<T>(IReadOnlyList<T> items, Func<T, string> id, HashSet<string> allIds)
    {
        ArgumentNullException.ThrowIfNull(items);
        var result = items.OrderBy(id, StringComparer.Ordinal).ToArray();
        foreach (var item in result)
        {
            var key = id(item);
            if (string.IsNullOrWhiteSpace(key) || !allIds.Add(key))
                throw new ArgumentException($"Missing or duplicate element ID '{key}'.");
        }
        return result;
    }
    private static PlannedModelPass Pass<T>(ModelBuildPass pass, T[] elements) => new(pass, elements.Cast<object>().ToArray());
}
