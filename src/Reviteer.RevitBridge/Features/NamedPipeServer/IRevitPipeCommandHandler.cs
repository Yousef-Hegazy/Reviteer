using Reviteer.Contracts;

namespace Reviteer.RevitBridge.Features.NamedPipeServer;

/// <summary>
/// Strategy interface for handling Named Pipe IPC commands inside RevitBridge.
/// </summary>
public interface IRevitPipeCommandHandler
{
    /// <summary>
    /// The IPC method name handled by this command handler.
    /// </summary>
    string Method { get; }

    /// <summary>
    /// Executes the IPC command asynchronously and returns a response envelope.
    /// </summary>
    Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken);
}
