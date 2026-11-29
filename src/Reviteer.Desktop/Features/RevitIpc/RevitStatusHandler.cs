using System.Text.Json;
using Microsoft.Extensions.Logging;
using Reviteer.Contracts;
using Reviteer.Desktop.Features.Health;

namespace Reviteer.Desktop.Features.RevitIpc;

public sealed class RevitStatusHandler(RevitIpcOptions options, ILogger<RevitIpcClient> logger) : IIpcRequestHandler
{
    public string Method => "revit.status";

    public async Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMilliseconds(750));
        var connected = false;
        await using var client = new RevitIpcClient(options, logger);
        try { await client.PingAsync(cancellationToken: timeout.Token).ConfigureAwait(false); connected = true; }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or TimeoutException or RevitIpcException) { }
        return new(request.Id, true, JsonSerializer.Serialize(new { connected }));
    }
}
