using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace Reviteer.RevitBridge.Features.ExecutionHost;

/// <summary>
/// Thread-safe FIFO command dispatcher backed by <see cref="IExternalEventSignal"/> so background
/// Named Pipe handlers can dispatch work onto Revit's single-threaded UI loop without blocking it.
/// </summary>
public sealed partial class RevitCommandDispatcher : IRevitCommandDispatcher
{
    private readonly IExternalEventSignal _signal;
    private readonly ExecutionHostOptions _options;
    private readonly ILogger<RevitCommandDispatcher> _logger;
    private readonly ConcurrentQueue<QueuedCommand> _queue = new();

    private int _pendingCount;
    private long _totalExecutedCount;
    private long _totalFailedCount;

    private readonly BuildActivity _activity;

    public RevitCommandDispatcher(
        IExternalEventSignal signal,
        ExecutionHostOptions options,
        ILogger<RevitCommandDispatcher> logger)
        : this(signal, options, logger, new BuildActivity())
    {
    }

    [Microsoft.Extensions.DependencyInjection.ActivatorUtilitiesConstructor]
    public RevitCommandDispatcher(
        IExternalEventSignal signal,
        ExecutionHostOptions options,
        ILogger<RevitCommandDispatcher> logger,
        BuildActivity activity)
    {
        ArgumentNullException.ThrowIfNull(activity);
        _activity = activity;
        ArgumentNullException.ThrowIfNull(signal);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);

        options.Validate();
        _signal = signal;
        _options = options;
        _logger = logger;
    }

    /// <inheritdoc />
    public int PendingCount => Math.Max(0, Volatile.Read(ref _pendingCount));

    /// <inheritdoc />
    public long TotalExecutedCount => Interlocked.Read(ref _totalExecutedCount);

    /// <inheritdoc />
    public long TotalFailedCount => Interlocked.Read(ref _totalFailedCount);

    /// <inheritdoc />
    public async Task<TResult> EnqueueAsync<TResult>(
        string commandName,
        Func<IRevitExecutionContext, TResult> execute,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(commandName);
        ArgumentNullException.ThrowIfNull(execute);
        cancellationToken.ThrowIfCancellationRequested();

        if (!_signal.IsInitialized)
        {
            LogRaiseFailed(_logger, commandName, ExternalEventDispatchStatus.Uninitialized);
            throw new InvalidOperationException(
                $"Cannot enqueue Revit UI command '{commandName}' before ExternalEvent is initialized.");
        }

        var reservedCount = Interlocked.Increment(ref _pendingCount);
        if (reservedCount > _options.MaxQueuedCommands)
        {
            Interlocked.Decrement(ref _pendingCount);
            throw new InvalidOperationException(
                $"Revit execution queue capacity ({_options.MaxQueuedCommands}) exceeded.");
        }

        var item = new QueuedCommand<TResult>(commandName, execute);
        _queue.Enqueue(item);
        LogCommandEnqueued(_logger, commandName, reservedCount);

        var status = _signal.Raise();
        if (status is not ExternalEventDispatchStatus.Accepted and not ExternalEventDispatchStatus.Pending)
        {
            CancelPendingItem(item);
            LogRaiseFailed(_logger, commandName, status);
            throw new InvalidOperationException(
                $"Failed to raise Revit ExternalEvent for command '{commandName}': {status}.");
        }

        try
        {
            return await WaitForCompletionAsync(item, commandName, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // A queued item is cancelled; an item already running on the UI thread cannot be stopped,
            // so the caller is told the outcome is unknown instead of being told it did not happen.
            var wasRunning = !item.TryCancel();
            if (!wasRunning)
            {
                Interlocked.Decrement(ref _pendingCount);
            }

            var timeout = IsBuildCommand(commandName) ? _options.BuildIdleTimeout : _options.CommandTimeout;
            LogCommandTimedOut(_logger, commandName, timeout.TotalSeconds);
            throw new TimeoutException(wasRunning
                ? $"OUTCOME_UNKNOWN: Revit UI command '{commandName}' is still running after {timeout.TotalSeconds:F1}s without progress."
                : $"Revit UI command '{commandName}' timed out after {timeout.TotalSeconds:F1}s.");
        }
        catch (OperationCanceledException)
        {
            CancelPendingItem(item);
            throw;
        }
    }

    private static bool IsBuildCommand(string commandName) =>
        string.Equals(commandName, "buildModel", StringComparison.Ordinal);

    // Build commands use an idle timeout that is extended while the build reports progress;
    // every other command keeps the short absolute timeout.
    private async Task<TResult> WaitForCompletionAsync<TResult>(
        QueuedCommand<TResult> item, string commandName, CancellationToken cancellationToken)
    {
        if (!IsBuildCommand(commandName))
        {
            return await item.Task.WaitAsync(_options.CommandTimeout, cancellationToken).ConfigureAwait(false);
        }

        var lastTick = _activity.ProgressTick;
        while (true)
        {
            try
            {
                return await item.Task.WaitAsync(_options.BuildIdleTimeout, cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException) when (_activity.ProgressTick != lastTick)
            {
                lastTick = _activity.ProgressTick;
            }
        }
    }

    /// <inheritdoc />
    public Task EnqueueAsync(
        string commandName,
        Action<IRevitExecutionContext> execute,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(execute);
        return EnqueueAsync(
            commandName,
            context =>
            {
                execute(context);
                return true;
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public int ExecutePending(IRevitExecutionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var executedInBatch = 0;

        while (executedInBatch < _options.MaxCommandsPerRaise && _queue.TryDequeue(out var item))
        {
            if (!item.TryBeginExecution())
            {
                continue;
            }

            Interlocked.Decrement(ref _pendingCount);

            try
            {
                item.Execute(context);
                Interlocked.Increment(ref _totalExecutedCount);
                LogCommandExecuted(_logger, item.CommandName);
            }
            catch (OperationCanceledException oce)
            {
                item.SetCanceled(oce.CancellationToken);
                LogCommandCanceled(_logger, item.CommandName);
            }
            catch (Exception ex)
            {
                Interlocked.Increment(ref _totalFailedCount);
                item.SetException(ex);
                LogCommandFailed(_logger, ex, item.CommandName);
            }

            executedInBatch++;
        }

        if (!_queue.IsEmpty)
        {
            var nextStatus = _signal.Raise();
            if (nextStatus is not ExternalEventDispatchStatus.Accepted and not ExternalEventDispatchStatus.Pending)
            {
                LogRaiseFailed(_logger, "continuation-batch", nextStatus);
            }
        }

        return executedInBatch;
    }

    private void CancelPendingItem(QueuedCommand item)
    {
        if (item.TryCancel())
        {
            Interlocked.Decrement(ref _pendingCount);
        }
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Enqueued Revit UI command '{CommandName}' (pending: {PendingCount}).")]
    private static partial void LogCommandEnqueued(ILogger logger, string commandName, int pendingCount);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Executed Revit UI command '{CommandName}'.")]
    private static partial void LogCommandExecuted(ILogger logger, string commandName);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Revit UI command '{CommandName}' canceled during execution.")]
    private static partial void LogCommandCanceled(ILogger logger, string commandName);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Revit UI command '{CommandName}' timed out after {TimeoutSeconds:F1}s.")]
    private static partial void LogCommandTimedOut(ILogger logger, string commandName, double timeoutSeconds);

    [LoggerMessage(Level = LogLevel.Error, Message = "Revit UI command '{CommandName}' failed during execution.")]
    private static partial void LogCommandFailed(ILogger logger, Exception ex, string commandName);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to raise Revit ExternalEvent for '{CommandName}': {DispatchStatus}.")]
    private static partial void LogRaiseFailed(ILogger logger, string commandName, ExternalEventDispatchStatus dispatchStatus);

    private abstract class QueuedCommand(string commandName)
    {
        private const int StatePending = 0;
        private const int StateRunning = 1;
        private const int StateCanceled = 2;

        private int _state = StatePending;

        public string CommandName { get; } = commandName;

        public bool TryBeginExecution()
            => Interlocked.CompareExchange(ref _state, StateRunning, StatePending) == StatePending;

        public bool TryCancel()
            => Interlocked.CompareExchange(ref _state, StateCanceled, StatePending) == StatePending;

        public abstract void Execute(IRevitExecutionContext context);

        public abstract void SetCanceled(CancellationToken cancellationToken);

        public abstract void SetException(Exception exception);
    }

    private sealed class QueuedCommand<TResult>(
        string commandName,
        Func<IRevitExecutionContext, TResult> work) : QueuedCommand(commandName)
    {
        private readonly Func<IRevitExecutionContext, TResult> _work = work;
        private readonly TaskCompletionSource<TResult> _tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<TResult> Task => _tcs.Task;

        public override void Execute(IRevitExecutionContext context)
        {
            var result = _work(context);
            _tcs.TrySetResult(result);
        }

        public override void SetCanceled(CancellationToken cancellationToken)
            => _tcs.TrySetCanceled(cancellationToken);

        public override void SetException(Exception exception)
            => _tcs.TrySetException(exception);
    }
}
