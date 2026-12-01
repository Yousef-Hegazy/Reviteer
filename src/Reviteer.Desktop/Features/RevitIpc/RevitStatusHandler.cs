using System.Text.Json;
using Microsoft.Extensions.Logging;
using Reviteer.Contracts;
using Reviteer.Desktop.Features.Health;

namespace Reviteer.Desktop.Features.RevitIpc;

public sealed class RevitStatusHandler(RevitAvailabilityDetector detector) : IIpcRequestHandler
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public static RevitStatusHandler Create(RevitIpcOptions options, ILogger<RevitIpcClient> logger) =>
        new(new RevitAvailabilityDetector(options, logger));

    public string Method => "revit.status";

    public async Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        var snapshot = await detector.InspectAsync(cancellationToken).ConfigureAwait(false);
        return new(request.Id, true, JsonSerializer.Serialize(snapshot, Options));
    }
}
