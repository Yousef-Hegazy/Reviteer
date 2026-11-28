using System.Text.Json;
using Reviteer.Contracts;
using Reviteer.Desktop.Features.Health;

namespace Reviteer.Desktop.Features.RevitIpc;

/// <summary>
/// Photino IPC handler forwarding "revit.ping" requests to RevitBridge via <see cref="IRevitIpcClient"/>.
/// </summary>
public sealed class RevitPingIpcHandler : IIpcRequestHandler
{
    private readonly IRevitIpcClient _client;

    public RevitPingIpcHandler(IRevitIpcClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        _client = client;
    }

    /// <inheritdoc />
    public string Method => "revit.ping";

    /// <inheritdoc />
    public async Task<IpcResponseEnvelope> HandleAsync(
        IpcRequestEnvelope request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        string? clientTimestamp = null;
        if (!string.IsNullOrWhiteSpace(request.PayloadJson))
        {
            var payload = JsonSerializer.Deserialize(request.PayloadJson, ReviteerJsonContext.Default.PingPayload);
            clientTimestamp = payload?.ClientTimestamp;
        }

        var pong = await _client.PingAsync(clientTimestamp, cancellationToken).ConfigureAwait(false);
        var pongJson = JsonSerializer.Serialize(pong, ReviteerJsonContext.Default.PongResponse);

        return new IpcResponseEnvelope(request.Id, Ok: true, PayloadJson: pongJson);
    }
}
