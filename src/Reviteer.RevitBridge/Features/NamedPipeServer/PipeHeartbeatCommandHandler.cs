using System.Globalization;
using Reviteer.Contracts;
using Reviteer.RevitBridge.Features.ExecutionHost;

namespace Reviteer.RevitBridge.Features.NamedPipeServer;

/// <summary>
/// Answers watchdog heartbeats. While a build owns Revit's UI thread the answer is produced on the pipe
/// thread (a queued probe would wait behind the build and look like a hang) and carries the build state
/// as <c>{"building":true,"progress":N}</c>.
/// </summary>
public sealed class PipeHeartbeatCommandHandler(IRevitCommandDispatcher dispatcher, BuildActivity activity) : IRevitPipeCommandHandler
{
    public PipeHeartbeatCommandHandler(IRevitCommandDispatcher dispatcher) : this(dispatcher, new BuildActivity())
    {
    }

    public string Method => "heartbeat";

    public async Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        if (request.PayloadJson is not null)
        {
            return new(request.Id, false, Error: "Heartbeat does not accept a payload.");
        }

        if (activity.IsBuilding)
        {
            return new(request.Id, true, BuildingPayload(activity.ProgressTick));
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            await dispatcher.EnqueueAsync(Method, static _ => true, deadline.Token).ConfigureAwait(false);
            return new(request.Id, true);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // A build may have started between the flag check and the queued probe.
            return activity.IsBuilding
                ? new(request.Id, true, BuildingPayload(activity.ProgressTick))
                : new(request.Id, false, Error: "Revit did not acknowledge the heartbeat.");
        }
    }

    private static string BuildingPayload(long progress) =>
        string.Create(CultureInfo.InvariantCulture, $"{{\"building\":true,\"progress\":{progress}}}");
}
