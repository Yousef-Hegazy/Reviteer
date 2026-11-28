using System.Reflection;
using System.Text.Json;
using Reviteer.Contracts;

namespace Reviteer.Desktop.Features.Health;

/// <summary>
/// Health check IPC handler responding to "ping" requests.
/// </summary>
public sealed class PingHandler : IIpcRequestHandler
{
    public string Method => "ping";

    public Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!string.IsNullOrWhiteSpace(request.PayloadJson))
        {
            _ = JsonSerializer.Deserialize(request.PayloadJson, ReviteerJsonContext.Default.PingPayload);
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
