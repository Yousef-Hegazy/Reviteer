using Reviteer.Contracts;
using Reviteer.RevitBridge.Features.ExecutionHost;

namespace Reviteer.RevitBridge.Features.NamedPipeServer;

/// <summary>Requests cancellation of the running build; honoured between passes, answered on the pipe thread.</summary>
public sealed class PipeCancelBuildCommandHandler(BuildActivity activity) : IRevitPipeCommandHandler
{
    public string Method => "cancelBuild";

    public Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        if (request.PayloadJson is not null)
        {
            return Task.FromResult(new IpcResponseEnvelope(request.Id, false, Error: "cancelBuild does not accept a payload."));
        }

        return Task.FromResult(new IpcResponseEnvelope(request.Id, true, activity.RequestCancel() ? "true" : "false"));
    }
}
