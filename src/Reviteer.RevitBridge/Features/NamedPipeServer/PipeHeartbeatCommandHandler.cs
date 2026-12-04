using Reviteer.Contracts;
using Reviteer.RevitBridge.Features.ExecutionHost;

namespace Reviteer.RevitBridge.Features.NamedPipeServer;

public sealed class PipeHeartbeatCommandHandler(IRevitCommandDispatcher dispatcher) : IRevitPipeCommandHandler
{
    public string Method => "heartbeat";

    public async Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        if (request.PayloadJson is not null)
        {
            return new(request.Id, false, Error: "Heartbeat does not accept a payload.");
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
            return new(request.Id, false, Error: "Revit did not acknowledge the heartbeat.");
        }
    }
}
