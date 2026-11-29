using System.Collections.Concurrent;

namespace Reviteer.RevitBridge.Features.ExecutionHost;

/// <summary>
/// Thread-safe in-memory capture sink for failure preprocessor records.
/// </summary>
public sealed class InMemoryFailureCaptureSink : IFailureCaptureSink
{
    private readonly ConcurrentQueue<FailureEventRecord> _records = new();

    /// <inheritdoc />
    public void Record(FailureEventRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        _records.Enqueue(record);
    }

    /// <inheritdoc />
    public IReadOnlyList<FailureEventRecord> GetRecords() => _records.ToArray();

    /// <inheritdoc />
    public void Clear()
    {
        while (_records.TryDequeue(out _))
        {
        }
    }
}

/// <summary>
/// Thread-safe in-memory capture sink for suppressed modal/task dialogs.
/// </summary>
public sealed class InMemoryDialogCaptureSink : IDialogCaptureSink
{
    private readonly ConcurrentQueue<SuppressedDialogRecord> _records = new();

    /// <inheritdoc />
    public void Record(SuppressedDialogRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        _records.Enqueue(record);
    }

    /// <inheritdoc />
    public IReadOnlyList<SuppressedDialogRecord> GetRecords() => _records.ToArray();

    /// <inheritdoc />
    public void Clear()
    {
        while (_records.TryDequeue(out _))
        {
        }
    }
}

/// <summary>
/// Default <see cref="IExternalEventSignal"/> implementation that reports
/// <see cref="ExternalEventDispatchStatus.Uninitialized"/> until bound to a live Revit ExternalEvent.
/// </summary>
public sealed class DeferredExternalEventSignal : IExternalEventSignal
{
    private Func<ExternalEventDispatchStatus>? _raiseCallback;

    /// <inheritdoc />
    public bool IsInitialized => Volatile.Read(ref _raiseCallback) is not null;

    /// <summary>
    /// Binds the live Revit ExternalEvent raise callback once initialized on the Revit UI thread.
    /// </summary>
    public void Bind(Func<ExternalEventDispatchStatus> raiseCallback)
    {
        ArgumentNullException.ThrowIfNull(raiseCallback);
        Volatile.Write(ref _raiseCallback, raiseCallback);
    }

    /// <summary>
    /// Clears the bound callback when the Revit host shuts down.
    /// </summary>
    public void Unbind() => Volatile.Write(ref _raiseCallback, null);

    /// <inheritdoc />
    public ExternalEventDispatchStatus Raise()
    {
        var callback = Volatile.Read(ref _raiseCallback);
        return callback is null ? ExternalEventDispatchStatus.Uninitialized : callback();
    }
}
