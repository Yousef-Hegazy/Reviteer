using System.Reflection;
using System.Text.Json;
using Reviteer.Contracts;

namespace Reviteer.RevitBridge.Features.NamedPipeServer;

/// <summary>
/// Built-in Named Pipe health check handler responding to "ping" requests.
/// </summary>
public sealed class PipePingCommandHandler : IRevitPipeCommandHandler
{
    /// <inheritdoc />
    public string Method => "ping";

    /// <inheritdoc />
    public Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        if (!string.IsNullOrWhiteSpace(request.PayloadJson))
        {
            _ = JsonSerializer.Deserialize(request.PayloadJson, ReviteerJsonContext.Default.PingPayload)
                ?? throw new JsonException("Ping payload cannot be null.");
        }

        var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "0.1.0";
        var pong = new PongResponse(
            Status: "ok",
            ServerTimestampUtc: DateTimeOffset.UtcNow.ToString("O"),
            Version: version);

        var payloadJson = JsonSerializer.Serialize(pong, ReviteerJsonContext.Default.PongResponse);
        var response = new IpcResponseEnvelope(request.Id, Ok: true, PayloadJson: payloadJson);
        return Task.FromResult(response);
    }
}
