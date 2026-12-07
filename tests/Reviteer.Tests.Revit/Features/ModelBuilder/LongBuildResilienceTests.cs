using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Reviteer.Contracts;
using Reviteer.Desktop.Features.ProcessWatchdog;
using Reviteer.RevitBridge.Features.ExecutionHost;
using Reviteer.RevitBridge.Features.ModelBuilder;
using Reviteer.RevitBridge.Features.NamedPipeServer;
using Xunit;

namespace Reviteer.Tests.Revit.Features.ModelBuilder;

public sealed class LongBuildResilienceTests
{
    [Fact]
    public async Task HeartbeatAnswersOnPipeThreadWithBuildStateWhileBuilding()
    {
        var activity = new BuildActivity();
        var handler = new PipeHeartbeatCommandHandler(new ThrowingDispatcher(), activity);
        activity.Begin();

        var reply = await handler.HandleAsync(new("h1", "heartbeat"), TestContext.Current.CancellationToken);

        Assert.True(reply.Ok);
        using var doc = JsonDocument.Parse(reply.PayloadJson!);
        Assert.True(doc.RootElement.GetProperty("building").GetBoolean());
    }

    [Fact]
    public async Task BuildIdleTimeoutIsExtendedWhileProgressAdvances()
    {
        var ct = TestContext.Current.CancellationToken;
        var activity = new BuildActivity();
        var dispatcher = NewDispatcher(activity, TimeSpan.FromMilliseconds(150));
        var release = new ManualResetEventSlim();
        var task = dispatcher.EnqueueAsync("buildModel", _ => { release.WaitHandle.WaitOne(TimeSpan.FromSeconds(30)); return 1; }, ct);
        var ui = Task.Run(() => dispatcher.ExecutePending(Context()), ct);

        for (var i = 0; i < 8; i++)
        {
            await Task.Delay(60, ct);
            activity.ReportProgress();
        }

        release.Set();
        Assert.Equal(1, await task);
        await ui;
    }

    [Fact]
    public async Task StalledRunningBuildReportsOutcomeUnknownInsteadOfCancelling()
    {
        var ct = TestContext.Current.CancellationToken;
        var dispatcher = NewDispatcher(new BuildActivity(), TimeSpan.FromMilliseconds(1500)); // generous: the command must start running before the idle timeout fires
        var release = new ManualResetEventSlim();
        var started = new ManualResetEventSlim();
        var task = dispatcher.EnqueueAsync("buildModel", _ => { started.Set(); release.WaitHandle.WaitOne(TimeSpan.FromSeconds(30)); return 1; }, ct);
        var ui = Task.Run(() => dispatcher.ExecutePending(Context()), ct);
        started.WaitHandle.WaitOne(TimeSpan.FromSeconds(30));

        var ex = await Assert.ThrowsAsync<TimeoutException>(() => task);
        Assert.StartsWith("OUTCOME_UNKNOWN", ex.Message, StringComparison.Ordinal);
        release.Set();
        await ui;
    }

    [Fact]
    public async Task RetryAfterCallerTimeoutIsRejectedWhileFirstBuildStillRuns()
    {
        var ct = TestContext.Current.CancellationToken;
        var activity = new BuildActivity();
        var ledger = new ModelBuildJobLedger(activity);
        var document = new BlockingDocument();
        var adapter = new Adapter(document);
        var dispatcher = NewDispatcher(activity, TimeSpan.FromMilliseconds(100));
        var builder = new RevitBridge.Features.ModelBuilder.ModelBuilder(dispatcher, adapter, ledger);
        var request = Request() with { JobId = "job-dup" };

        var first = builder.BuildAsync(request, cancellationToken: ct);
        var ui = Task.Run(() => dispatcher.ExecutePending(Context()), ct);
        document.Started.WaitHandle.WaitOne(TimeSpan.FromSeconds(30));
        await Assert.ThrowsAsync<TimeoutException>(() => first);

        var retry = await builder.BuildAsync(request, cancellationToken: ct);
        Assert.False(retry.Succeeded);
        Assert.Contains(retry.Errors, e => e.StartsWith("BUILD_IN_PROGRESS", StringComparison.Ordinal));
        Assert.Equal(1, adapter.OpenCount);

        document.Release.Set();
        await ui;
        Assert.False(activity.IsBuilding);
    }

    [Fact]
    public async Task CancelBuildStopsBetweenPassesAndSavesNothing()
    {
        var ct = TestContext.Current.CancellationToken;
        var activity = new BuildActivity();
        var ledger = new ModelBuildJobLedger(activity);
        var document = new BlockingDocument();
        var dispatcher = NewDispatcher(activity, TimeSpan.FromSeconds(30));
        var builder = new RevitBridge.Features.ModelBuilder.ModelBuilder(dispatcher, new Adapter(document), ledger);
        var cancel = new PipeCancelBuildCommandHandler(activity);

        var build = builder.BuildAsync(Request() with { JobId = "job-cancel" }, cancellationToken: ct);
        var ui = Task.Run(() => dispatcher.ExecutePending(Context()), ct);
        document.Started.WaitHandle.WaitOne(TimeSpan.FromSeconds(30));

        var reply = await cancel.HandleAsync(new("c1", "cancelBuild"), ct);
        Assert.Equal("true", reply.PayloadJson);
        document.Release.Set();

        var response = await build;
        await ui;
        Assert.False(response.Succeeded);
        Assert.Contains(response.Errors, e => e.StartsWith("BUILD_CANCELLED", StringComparison.Ordinal));
        Assert.Equal(1, document.PassesExecuted);
        Assert.False(document.Saved);
    }

    [Fact]
    public async Task WatchdogDoesNotReportHangWhileBuildProgressAdvances()
    {
        var clock = new ManualClock();
        long progress = 0;
        var watchdog = new RevitProcessWatchdog(
            _ => Task.FromResult(new HeartbeatReply(true, true, ++progress)), () => true, clock);

        for (var i = 0; i < 12; i++)
        {
            clock.Advance(TimeSpan.FromMinutes(5));
            await watchdog.SampleAsync(CancellationToken.None);
        }

        Assert.Equal(RevitRecoveryState.Responsive, watchdog.Snapshot.State);
        Assert.True(watchdog.Snapshot.BuildInProgress);
    }

    [Fact]
    public async Task WatchdogReportsHangWhenBuildProgressStalls()
    {
        var clock = new ManualClock();
        var watchdog = new RevitProcessWatchdog(
            _ => Task.FromResult(new HeartbeatReply(true, true, 7)), () => true, clock);

        await watchdog.SampleAsync(CancellationToken.None);
        clock.Advance(TimeSpan.FromMinutes(16));
        await watchdog.SampleAsync(CancellationToken.None);

        Assert.Equal(RevitRecoveryState.HeartbeatTimedOut, watchdog.Snapshot.State);
    }

    private static RevitCommandDispatcher NewDispatcher(BuildActivity activity, TimeSpan buildIdle) =>
        new(new NoopSignal(), new ExecutionHostOptions { BuildIdleTimeout = buildIdle }, NullLogger<RevitCommandDispatcher>.Instance, activity);

    private static RevitExecutionContext Context() =>
        new(null, new InMemoryFailureCaptureSink(), new InMemoryDialogCaptureSink(), CancellationToken.None);

    private static BuildRevitModelRequest Request() => new(
        new SemanticBuildingModel
        {
            Levels = [new BuildingLevel("L1", "Level 1", 0)],
            Walls = [new WallElement("W1", "L1", new Point2(0, 0), new Point2(5000, 0), 200, 3000)]
        },
        null,
        Path.GetFullPath("output.rvt"));

    private sealed class NoopSignal : IExternalEventSignal
    {
        public bool IsInitialized => true;
        public ExternalEventDispatchStatus Raise() => ExternalEventDispatchStatus.Accepted;
    }

    private sealed class ThrowingDispatcher : IRevitCommandDispatcher
    {
        public int PendingCount => 0;
        public long TotalExecutedCount => 0;
        public long TotalFailedCount => 0;
        public int ExecutePending(IRevitExecutionContext context) => 0;
        public Task<T> EnqueueAsync<T>(string name, Func<IRevitExecutionContext, T> execute, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("Heartbeat must not queue behind a build.");
        public Task EnqueueAsync(string name, Action<IRevitExecutionContext> execute, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("Heartbeat must not queue behind a build.");
    }

    private sealed class Adapter(BlockingDocument document) : IRevitModelBuildAdapter
    {
        public int OpenCount { get; private set; }
        public IModelBuildDocument Open(IRevitExecutionContext context, BuildRevitModelRequest request)
        {
            OpenCount++;
            return document;
        }
    }

    /// <summary>The first pass blocks until released, simulating a long Revit pass.</summary>
    private sealed class BlockingDocument : IModelBuildDocument
    {
        public ManualResetEventSlim Started { get; } = new();
        public ManualResetEventSlim Release { get; } = new();
        public int PassesExecuted { get; private set; }
        public bool Saved { get; private set; }

        public RevitBuildPassSummary ExecutePass(PlannedModelPass pass, IDictionary<string, long> elementIds, CancellationToken cancellationToken)
        {
            PassesExecuted++;
            if (PassesExecuted == 1)
            {
                Started.Set();
                Release.WaitHandle.WaitOne(TimeSpan.FromSeconds(30));
            }

            return new(pass.Pass.ToString(), pass.Elements.Count, 0, [], [], pass.Elements.Count, 0);
        }

        public void Save(string outputPath) => Saved = true;
        public void Dispose() { }
    }

    private sealed class ManualClock : TimeProvider
    {
        private long _ticks;
        public override long GetTimestamp() => _ticks;
        public void Advance(TimeSpan span) => _ticks += (long)(span.TotalSeconds * TimestampFrequency);
    }
}
