namespace Reviteer.RevitBridge.Features.ExecutionHost;

/// <summary>
/// Thread-safe snapshot of the long-running model build so pipe threads can answer heartbeats,
/// extend idle timeouts and request cancellation without touching Revit's UI thread.
/// </summary>
public sealed class BuildActivity : IDisposable
{
    public void Dispose()
    {
        lock (_gate)
        {
            _cancel?.Dispose();
            _cancel = null;
        }
    }

    private readonly object _gate = new();
    private CancellationTokenSource? _cancel;
    private long _progressTick;
    private int _building;

    public bool IsBuilding => Volatile.Read(ref _building) != 0;

    /// <summary>Monotonic counter bumped whenever the build makes progress.</summary>
    public long ProgressTick => Interlocked.Read(ref _progressTick);

    public void ReportProgress() => Interlocked.Increment(ref _progressTick);

    /// <summary>Marks a build as running and returns a token that fires when cancellation is requested.</summary>
    public CancellationToken Begin()
    {
        lock (_gate)
        {
            _cancel?.Dispose();
            _cancel = new CancellationTokenSource();
            Volatile.Write(ref _building, 1);
            ReportProgress();
            return _cancel.Token;
        }
    }

    public void End()
    {
        lock (_gate)
        {
            Volatile.Write(ref _building, 0);
            ReportProgress();
        }
    }

    /// <summary>Requests cancellation of the running build; it is honoured between passes.</summary>
    public bool RequestCancel()
    {
        lock (_gate)
        {
            if (!IsBuilding || _cancel is null)
            {
                return false;
            }

            _cancel.Cancel();
            return true;
        }
    }

    public bool CancelRequested
    {
        get
        {
            lock (_gate)
            {
                return _cancel?.IsCancellationRequested == true;
            }
        }
    }
}
