using Reviteer.Contracts;

namespace Reviteer.Desktop.Features.Health;

/// <summary>
/// Strategy interface for vertical slice IPC request handlers.
/// </summary>
public interface IIpcRequestHandler
{
    /// <summary>
    /// The IPC method name handled by this slice.
    /// </summary>
    string Method { get; }

    /// <summary>
    /// Handles an incoming IPC request asynchronously.
    /// </summary>
    Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken);
}

public interface IProgressIpcRequestHandler : IIpcRequestHandler
{
    Task<IpcResponseEnvelope> HandleAsync(
        IpcRequestEnvelope request, Action<string> reportProgress, CancellationToken cancellationToken);
}
