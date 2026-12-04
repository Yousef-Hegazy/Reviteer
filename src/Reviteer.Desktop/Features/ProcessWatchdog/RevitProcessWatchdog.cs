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

public sealed record RevitWatchdogSnapshot(RevitRecoveryState State, int ConsecutiveMisses);

public sealed class RevitProcessWatchdog
{
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan HangThreshold = TimeSpan.FromMinutes(2);
    private readonly Func<CancellationToken, Task<bool>> _probe;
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
            return pong.Ok && pong.PayloadJson is null;
        }, IsRevitRunning, TimeProvider.System)
    {
    }

    public RevitProcessWatchdog(Func<CancellationToken, Task<bool>> probe, Func<bool> isRevitRunning, TimeProvider clock)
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
        bool responsive;
        try
        {
            responsive = await _probe(probeToken.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            responsive = false;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException
            or RevitIpcException or JsonException or InvalidDataException)
        {
            responsive = false;
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (responsive)
        {
            _firstMiss = null;
            Volatile.Write(ref _snapshot, new(RevitRecoveryState.Responsive, 0));
            return;
        }

        if (previous.State == RevitRecoveryState.WaitingForRevit)
        {
            return;
        }

        _firstMiss ??= sampleStarted;
        var state = !_isRevitRunning()
            ? RevitRecoveryState.ProcessExited
            : _clock.GetElapsedTime(_firstMiss.Value) >= HangThreshold
                ? RevitRecoveryState.HeartbeatTimedOut
                : previous.State;
        Volatile.Write(ref _snapshot, new(state, previous.ConsecutiveMisses + 1));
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
