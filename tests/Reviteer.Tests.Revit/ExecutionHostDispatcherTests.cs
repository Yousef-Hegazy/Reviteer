using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Reviteer.RevitBridge.Features.ExecutionHost;
using Xunit;

namespace Reviteer.Tests.Revit;

public sealed class ExecutionHostDispatcherTests
{
    [Fact]
    public void AddExecutionHostRegistersCoreServices()
    {
        var services = new ServiceCollection();
        services.AddExecutionHost(o =>
        {
            o.MaxQueuedCommands = 32;
            o.MaxCommandsPerRaise = 4;
        });

        using var provider = services.BuildServiceProvider();

        Assert.NotNull(provider.GetRequiredService<ExecutionHostOptions>());
        Assert.NotNull(provider.GetRequiredService<IRevitCommandDispatcher>());
        Assert.NotNull(provider.GetRequiredService<IExternalEventSignal>());
        Assert.NotNull(provider.GetRequiredService<IFailureCaptureSink>());
        Assert.NotNull(provider.GetRequiredService<IDialogCaptureSink>());
        Assert.NotNull(provider.GetRequiredService<RevitFailureProcessor>());
        Assert.NotNull(provider.GetRequiredService<RevitDialogSuppressionPolicy>());
    }

    [Fact]
    public async Task EnqueueBeforeExternalEventInitializedThrowsAndLeavesQueueClean()
    {
        var ct = TestContext.Current.CancellationToken;
        var signal = new DeferredExternalEventSignal();
        var dispatcher = new RevitCommandDispatcher(
            signal,
            new ExecutionHostOptions(),
            NullLogger<RevitCommandDispatcher>.Instance);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            dispatcher.EnqueueAsync("uninitialized.cmd", _ => 42, ct));

        Assert.Contains("before ExternalEvent is initialized", ex.Message, StringComparison.Ordinal);
        Assert.Equal(0, dispatcher.PendingCount);
    }

    [Fact]
    public async Task EnqueuedCommandsExecuteFifoOnSimulatedUiThreadAndReturnResults()
    {
        var ct = TestContext.Current.CancellationToken;
        var signal = new DeferredExternalEventSignal();
        var executionOrder = new List<string>();
        var raiseCount = 0;

        signal.Bind(() =>
        {
            var current = Interlocked.Increment(ref raiseCount);
            return current == 1 ? ExternalEventDispatchStatus.Accepted : ExternalEventDispatchStatus.Pending;
        });

        var dispatcher = new RevitCommandDispatcher(
            signal,
            new ExecutionHostOptions(),
            NullLogger<RevitCommandDispatcher>.Instance);

        var t1 = dispatcher.EnqueueAsync("pass-1-levels", _ =>
        {
            executionOrder.Add("levels");
            return 10;
        }, ct);

        var t2 = dispatcher.EnqueueAsync("pass-2-walls", _ =>
        {
            executionOrder.Add("walls");
            return 20;
        }, ct);

        var t3 = dispatcher.EnqueueAsync("pass-3-void", _ =>
        {
            executionOrder.Add("void");
        }, ct);

        Assert.Equal(3, dispatcher.PendingCount);

        var context = CreateContext();
        var executed = dispatcher.ExecutePending(context);

        Assert.Equal(3, executed);
        Assert.Equal(0, dispatcher.PendingCount);
        Assert.Equal(3, dispatcher.TotalExecutedCount);
        Assert.Equal(0, dispatcher.TotalFailedCount);
        Assert.Equal(["levels", "walls", "void"], executionOrder);
        Assert.Equal(10, await t1);
        Assert.Equal(20, await t2);
        await t3;
    }

    [Fact]
    public async Task BatchCapLimitsCommandsPerRaiseAndReRaisesForRemainingItems()
    {
        var ct = TestContext.Current.CancellationToken;
        var signal = new RecordingExternalEventSignal(ExternalEventDispatchStatus.Accepted);
        var dispatcher = new RevitCommandDispatcher(
            signal,
            new ExecutionHostOptions { MaxCommandsPerRaise = 2 },
            NullLogger<RevitCommandDispatcher>.Instance);

        var tasks = Enumerable.Range(1, 5)
            .Select(i => dispatcher.EnqueueAsync($"cmd-{i}", _ => i, ct))
            .ToArray();

        Assert.Equal(5, signal.RaiseCount);
        Assert.Equal(5, dispatcher.PendingCount);

        var context = CreateContext();

        Assert.Equal(2, dispatcher.ExecutePending(context));
        Assert.Equal(6, signal.RaiseCount);
        Assert.Equal(3, dispatcher.PendingCount);

        Assert.Equal(2, dispatcher.ExecutePending(context));
        Assert.Equal(7, signal.RaiseCount);
        Assert.Equal(1, dispatcher.PendingCount);

        Assert.Equal(1, dispatcher.ExecutePending(context));
        Assert.Equal(7, signal.RaiseCount);
        Assert.Equal(0, dispatcher.PendingCount);

        var results = await Task.WhenAll(tasks);
        Assert.Equal([1, 2, 3, 4, 5], results);
    }

    [Fact]
    public async Task QueueCapacityEnforcesBackpressureAndRecoversAfterDrain()
    {
        var ct = TestContext.Current.CancellationToken;
        var signal = new RecordingExternalEventSignal(ExternalEventDispatchStatus.Accepted);
        var dispatcher = new RevitCommandDispatcher(
            signal,
            new ExecutionHostOptions { MaxQueuedCommands = 2 },
            NullLogger<RevitCommandDispatcher>.Instance);

        var t1 = dispatcher.EnqueueAsync("cmd-1", _ => 1, ct);
        var t2 = dispatcher.EnqueueAsync("cmd-2", _ => 2, ct);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            dispatcher.EnqueueAsync("cmd-3", _ => 3, ct));

        Assert.Equal(2, dispatcher.PendingCount);
        Assert.Equal(2, dispatcher.ExecutePending(CreateContext()));
        Assert.Equal(1, await t1);
        Assert.Equal(2, await t2);

        var t4 = dispatcher.EnqueueAsync("cmd-4", _ => 4, ct);
        Assert.Equal(1, dispatcher.ExecutePending(CreateContext()));
        Assert.Equal(4, await t4);
    }

    [Fact]
    public async Task DeniedRaiseFailsImmediatelyWithoutLeakingQueueCapacity()
    {
        var ct = TestContext.Current.CancellationToken;
        var signal = new RecordingExternalEventSignal(ExternalEventDispatchStatus.Denied);
        var dispatcher = new RevitCommandDispatcher(
            signal,
            new ExecutionHostOptions { MaxQueuedCommands = 1 },
            NullLogger<RevitCommandDispatcher>.Instance);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            dispatcher.EnqueueAsync("denied-cmd", _ => 1, ct));

        Assert.Equal(0, dispatcher.PendingCount);

        signal.NextStatus = ExternalEventDispatchStatus.Accepted;
        var task = dispatcher.EnqueueAsync("accepted-cmd", _ => 99, ct);
        Assert.Equal(1, dispatcher.ExecutePending(CreateContext()));
        Assert.Equal(99, await task);
    }

    [Fact]
    public async Task CanceledAndTimedOutCommandsAreSkippedOnUiThread()
    {
        var ct = TestContext.Current.CancellationToken;
        var signal = new RecordingExternalEventSignal(ExternalEventDispatchStatus.Accepted);
        var dispatcher = new RevitCommandDispatcher(
            signal,
            new ExecutionHostOptions
            {
                CommandTimeout = TimeSpan.FromMilliseconds(80),
                MaxQueuedCommands = 2
            },
            NullLogger<RevitCommandDispatcher>.Instance);

        var ran = new List<string>();

        using var callerCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var canceledTask = dispatcher.EnqueueAsync("canceled-cmd", _ => ran.Add("canceled"), callerCts.Token);
        await callerCts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => canceledTask);

        await Assert.ThrowsAsync<TimeoutException>(() =>
            dispatcher.EnqueueAsync("timeout-cmd", _ => ran.Add("timeout"), ct));

        Assert.Equal(0, dispatcher.PendingCount);

        var healthyTask = dispatcher.EnqueueAsync("healthy-cmd", _ =>
        {
            ran.Add("healthy");
            return "ok";
        }, ct);

        var executed = dispatcher.ExecutePending(CreateContext());
        Assert.Equal(1, executed);
        Assert.Equal("ok", await healthyTask);
        Assert.Equal(["healthy"], ran);
    }

    [Fact]
    public async Task FaultingCommandPropagatesExceptionAndIsolatesSubsequentCommands()
    {
        var ct = TestContext.Current.CancellationToken;
        var signal = new RecordingExternalEventSignal(ExternalEventDispatchStatus.Accepted);
        var dispatcher = new RevitCommandDispatcher(
            signal,
            new ExecutionHostOptions(),
            NullLogger<RevitCommandDispatcher>.Instance);

        var failingTask = dispatcher.EnqueueAsync<int>(
            "boom-cmd",
            _ => throw new InvalidOperationException("Simulated Revit API failure"),
            ct);

        var healthyTask = dispatcher.EnqueueAsync("next-cmd", _ => 7, ct);

        var executed = dispatcher.ExecutePending(CreateContext());

        Assert.Equal(2, executed);
        Assert.Equal(1, dispatcher.TotalExecutedCount);
        Assert.Equal(1, dispatcher.TotalFailedCount);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => failingTask);
        Assert.Equal("Simulated Revit API failure", ex.Message);
        Assert.Equal(7, await healthyTask);
    }

    private static RevitExecutionContext CreateContext()
        => new(
            nativeUiApplication: null,
            failures: new InMemoryFailureCaptureSink(),
            dialogs: new InMemoryDialogCaptureSink(),
            cancellationToken: CancellationToken.None);

    private sealed class RecordingExternalEventSignal(ExternalEventDispatchStatus initialStatus) : IExternalEventSignal
    {
        private int _raiseCount;

        public ExternalEventDispatchStatus NextStatus { get; set; } = initialStatus;

        public int RaiseCount => Volatile.Read(ref _raiseCount);

        public bool IsInitialized => true;

        public ExternalEventDispatchStatus Raise()
        {
            Interlocked.Increment(ref _raiseCount);
            return NextStatus;
        }
    }
}
