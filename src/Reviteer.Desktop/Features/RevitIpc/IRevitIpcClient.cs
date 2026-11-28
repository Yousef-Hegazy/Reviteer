using System.Text.Json.Serialization.Metadata;
using Reviteer.Contracts;

namespace Reviteer.Desktop.Features.RevitIpc;

/// <summary>
/// Asynchronous client contract for communicating with RevitBridge over ACL-restricted Named Pipes.
/// </summary>
public interface IRevitIpcClient
{
    /// <summary>
    /// Sends an IPC request envelope and awaits its correlated response envelope.
    /// </summary>
    Task<IpcResponseEnvelope> SendAsync(IpcRequestEnvelope request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sends a typed health ping command to RevitBridge and returns the parsed pong response.
    /// </summary>
    Task<PongResponse> PingAsync(string? clientTimestamp = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Serializes a typed request payload and deserializes the typed response payload via <see cref="ReviteerJsonContext"/> metadata.
    /// </summary>
    Task<TResponse?> SendCommandAsync<TRequest, TResponse>(
        string method,
        TRequest payload,
        JsonTypeInfo<TRequest> requestTypeInfo,
        JsonTypeInfo<TResponse> responseTypeInfo,
        CancellationToken cancellationToken = default);
}
