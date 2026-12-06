using System.Runtime.Versioning;
using System.Text.Json;
using Reviteer.Contracts;
using Reviteer.Desktop.Features.Health;

namespace Reviteer.Desktop.Features.AiProviders;

/// <summary>Reports whether local AI-response capture is on so Settings can show a visible indicator.</summary>
[SupportedOSPlatform("windows")]
public sealed class AiTraceStatusHandler(AiResponseTrace trace) : IIpcRequestHandler
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    public string Method => "diagnostics.aiTraceStatus";

    public async Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        var enabled = await trace.IsCaptureEnabledAsync(cancellationToken).ConfigureAwait(false);
        return new(request.Id, true, JsonSerializer.Serialize(new { enabled }, Options));
    }
}
