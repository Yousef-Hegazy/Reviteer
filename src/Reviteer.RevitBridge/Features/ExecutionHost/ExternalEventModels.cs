namespace Reviteer.RevitBridge.Features.ExecutionHost;

/// <summary>
/// Dispatch status returned when signaling Revit's ExternalEvent queue.
/// </summary>
public enum ExternalEventDispatchStatus
{
    Accepted = 0,
    Pending = 1,
    Denied = 2,
    TimedOut = 3,
    Uninitialized = 4
}

/// <summary>
/// Adapter abstraction for signaling Revit's UI thread to wake up and drain queued commands.
/// </summary>
public interface IExternalEventSignal
{
    /// <summary>
    /// Gets whether the underlying Revit ExternalEvent has been initialized on the UI thread.
    /// </summary>
    bool IsInitialized { get; }

    /// <summary>
    /// Signals Revit to invoke the registered ExternalEvent handler on the next UI idle cycle.
    /// </summary>
    ExternalEventDispatchStatus Raise();
}

/// <summary>
/// Execution context passed to commands running on Revit's UI thread.
/// </summary>
public interface IRevitExecutionContext
{
    /// <summary>
    /// Gets the live Revit <c>UIApplication</c> instance when hosted inside Revit, or <see langword="null"/> in headless tests.
    /// </summary>
    object? NativeUiApplication { get; }

    /// <summary>
    /// Gets the sink that captures deterministic failure preprocessor records.
    /// </summary>
    IFailureCaptureSink Failures { get; }

    /// <summary>
    /// Gets the sink that captures suppressed modal/task dialog records.
    /// </summary>
    IDialogCaptureSink Dialogs { get; }

    /// <summary>
    /// Gets the cancellation token associated with the current execution pass.
    /// </summary>
    CancellationToken CancellationToken { get; }
}

/// <summary>
/// Concrete implementation of <see cref="IRevitExecutionContext"/>.
/// </summary>
public sealed class RevitExecutionContext : IRevitExecutionContext
{
    public RevitExecutionContext(
        object? nativeUiApplication,
        IFailureCaptureSink failures,
        IDialogCaptureSink dialogs,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(failures);
        ArgumentNullException.ThrowIfNull(dialogs);

        NativeUiApplication = nativeUiApplication;
        Failures = failures;
        Dialogs = dialogs;
        CancellationToken = cancellationToken;
    }

    /// <inheritdoc />
    public object? NativeUiApplication { get; }

    /// <inheritdoc />
    public IFailureCaptureSink Failures { get; }

    /// <inheritdoc />
    public IDialogCaptureSink Dialogs { get; }

    /// <inheritdoc />
    public CancellationToken CancellationToken { get; }
}

/// <summary>
/// Thread-safe command dispatcher marshaling background IPC operations onto Revit's UI thread.
/// </summary>
public interface IRevitCommandDispatcher
{
    /// <summary>
    /// Gets the number of commands currently buffered in the queue.
    /// </summary>
    int PendingCount { get; }

    /// <summary>
    /// Gets the cumulative count of successfully executed commands.
    /// </summary>
    long TotalExecutedCount { get; }

    /// <summary>
    /// Gets the cumulative count of commands that faulted during UI-thread execution.
    /// </summary>
    long TotalFailedCount { get; }

    /// <summary>
    /// Enqueues a work item returning a value to execute on Revit's UI thread.
    /// </summary>
    Task<TResult> EnqueueAsync<TResult>(
        string commandName,
        Func<IRevitExecutionContext, TResult> execute,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Enqueues a void work item to execute on Revit's UI thread.
    /// </summary>
    Task EnqueueAsync(
        string commandName,
        Action<IRevitExecutionContext> execute,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Drains queued commands sequentially on Revit's UI thread up to the configured batch cap.
    /// </summary>
    int ExecutePending(IRevitExecutionContext context);
}
