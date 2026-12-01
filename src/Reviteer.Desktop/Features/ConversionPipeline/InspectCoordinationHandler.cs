using System.Text.Json;
using Reviteer.Contracts;
using Reviteer.Desktop.Features.Health;

namespace Reviteer.Desktop.Features.ConversionPipeline;

public sealed class InspectCoordinationHandler(CadCoordinationService coordination) : IIpcRequestHandler
{
    public string Method => "coordination.inspect";

    public async Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.Deserialize(
            request.PayloadJson ?? "null",
            ReviteerJsonContext.Default.InspectCadCoordinationRequest)
            ?? throw new JsonException("Coordination inspect request payload is required.");

        var decision = await coordination.InspectAsync(payload, cancellationToken).ConfigureAwait(false);
        return new IpcResponseEnvelope(
            request.Id,
            true,
            JsonSerializer.Serialize(decision, ReviteerJsonContext.Default.CadCoordinationDecision));
    }
}
