using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Reviteer.Contracts;
using Reviteer.Desktop.Features.RevitIpc;

namespace Reviteer.Desktop.Features.ProcessWatchdog;

public enum RevitRecoveryState
{
    WaitingForRevit,
    Responsive,
    HeartbeatTimedOut,
    ProcessExited
}

public sealed record RevitWatchdogSnapshot(RevitRecoveryState State, int ConsecutiveMisses)
{
    /// <summary>True while the bridge reports a model build in progress (a long build is not a hang).</summary>
    public bool BuildInProgress { get; init; }
}

/// <summary>Heartbeat answer: whether the bridge replied, and the build state it reported.</summary>
public sealed record HeartbeatReply(bool Responsive, bool Building = false, long Progress = 0);

public sealed class RevitProcessWatchdog
{
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan HangThreshold = TimeSpan.FromMinutes(2);
    // A build may legitimately sit in one Revit pass for a long time; only a build whose progress
    // counter has not moved for this long is treated as hung.
    private static readonly TimeSpan BuildStallThreshold = TimeSpan.FromMinutes(15);
    private readonly Func<CancellationToken, Task<HeartbeatReply>> _probe;
    private long? _lastProgressChange;
    private long _lastProgress = -1;
    private readonly Func<bool> _isRevitRunning;
    private readonly TimeProvider _clock;
    private long? _firstMiss;
    private RevitWatchdogSnapshot _snapshot = new(RevitRecoveryState.WaitingForRevit, 0);

    public RevitProcessWatchdog(RevitIpcOptions options, ILogger<RevitIpcClient> logger)
        : this(async token =>
        {
            await using var client = new RevitIpcClient(options, logger);
            var pong = await client.SendAsync(new(Guid.NewGuid().ToString("N"), "heartbeat"), token)
                .ConfigureAwait(false);
            return ParseReply(pong);
        }, IsRevitRunning, TimeProvider.System)
    {
    }

    public RevitProcessWatchdog(Func<CancellationToken, Task<bool>> probe, Func<bool> isRevitRunning, TimeProvider clock)
        : this(async token => new HeartbeatReply(await probe(token).ConfigureAwait(false)), isRevitRunning, clock)
    {
    }

    public RevitProcessWatchdog(Func<CancellationToken, Task<HeartbeatReply>> probe, Func<bool> isRevitRunning, TimeProvider clock)
    {
        _probe = probe;
        _isRevitRunning = isRevitRunning;
        _clock = clock;
    }

    public RevitWatchdogSnapshot Snapshot => Volatile.Read(ref _snapshot);

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(PollInterval, _clock);
        try
        {
            do
            {
                await SampleAsync(cancellationToken).ConfigureAwait(false);
            }
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Desktop shut down.
        }
    }

    // The polling loop owns sampling and state transitions.
    public async Task SampleAsync(CancellationToken cancellationToken)
    {
        var previous = Snapshot;
        var sampleStarted = _clock.GetTimestamp();
        using var deadline = new CancellationTokenSource(ProbeTimeout, _clock);
        using var probeToken = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        var reply = new HeartbeatReply(false);
        try
        {
            reply = await _probe(probeToken.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            // Probe timed out: treated as a miss below.
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException
            or RevitIpcException or JsonException or InvalidDataException)
        {
            // Probe failed: treated as a miss below.
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (reply.Responsive)
        {
            var now = _clock.GetTimestamp();
            if (!reply.Building)
            {
                _lastProgressChange = null;
                _lastProgress = -1;
            }
            else if (_lastProgressChange is null || reply.Progress != _lastProgress)
            {
                _lastProgress = reply.Progress;
                _lastProgressChange = now;
            }

            // Answered on the pipe thread: the process is alive. A build is only a hang once its progress stalls.
            var stalled = reply.Building && _lastProgressChange is { } changed
                && _clock.GetElapsedTime(changed, now) >= BuildStallThreshold;
            _firstMiss = null;
            Volatile.Write(ref _snapshot, new(stalled ? RevitRecoveryState.HeartbeatTimedOut : RevitRecoveryState.Responsive, 0)
            {
                BuildInProgress = reply.Building
            });
            return;
        }

        if (previous.State == RevitRecoveryState.WaitingForRevit)
        {
            return;
        }

        _firstMiss ??= sampleStarted;
        // While a build is running, missed probes are tolerated for as long as a stalled build would be.
        var threshold = previous.BuildInProgress ? BuildStallThreshold : HangThreshold;
        var state = !_isRevitRunning()
            ? RevitRecoveryState.ProcessExited
            : _clock.GetElapsedTime(_firstMiss.Value) >= threshold
                ? RevitRecoveryState.HeartbeatTimedOut
                : previous.State;
        Volatile.Write(ref _snapshot, new(state, previous.ConsecutiveMisses + 1) { BuildInProgress = previous.BuildInProgress });
    }

    private static HeartbeatReply ParseReply(IpcResponseEnvelope pong)
    {
        if (!pong.Ok)
        {
            return new(false);
        }

        if (pong.PayloadJson is null)
        {
            return new(true);
        }

        using var doc = JsonDocument.Parse(pong.PayloadJson);
        var root = doc.RootElement;
        var building = root.TryGetProperty("building", out var b) && b.ValueKind == JsonValueKind.True;
        var progress = root.TryGetProperty("progress", out var p) && p.TryGetInt64(out var value) ? value : 0;
        return new(true, building, progress);
    }

    private static bool IsRevitRunning()
    {
        using var current = Process.GetCurrentProcess();
        var processes = Process.GetProcessesByName("Revit");
        try
        {
            foreach (var process in processes)
            {
                try
                {
                    if (process.SessionId == current.SessionId && !process.HasExited)
                    {
                        return true;
                    }
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    // The process exited during enumeration or belongs to an inaccessible session.
                }
            }

            return false;
        }
        finally
        {
            foreach (var process in processes)
            {
                process.Dispose();
            }
        }
    }
}
