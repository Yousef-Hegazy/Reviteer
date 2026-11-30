using System.Text.Json;
using Reviteer.Contracts;
using Reviteer.RevitBridge.Features.ExecutionHost;
#if REVIT_API_AVAILABLE
using Autodesk.Revit.UI;
#endif

namespace Reviteer.RevitBridge.Features.NamedPipeServer;

public sealed class PipeOpenDocumentCommandHandler(IRevitCommandDispatcher dispatcher) : IRevitPipeCommandHandler
{
    public string Method => "openDocument";

    public async Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.PayloadJson)) throw new JsonException("Open document request is required.");
        var payload = JsonSerializer.Deserialize(request.PayloadJson, ReviteerJsonContext.Default.OpenRevitDocumentRequest)
            ?? throw new JsonException("Open document request cannot be null.");

        var full = Path.GetFullPath(payload.Path);
        if (!Path.IsPathFullyQualified(payload.Path)
            || !string.Equals(Path.GetExtension(full), ".rvt", StringComparison.OrdinalIgnoreCase)
            || !string.Equals(full, payload.Path, StringComparison.OrdinalIgnoreCase)
            || !File.Exists(full))
        {
            throw new ArgumentException("An existing canonical absolute .rvt path is required.");
        }

#if REVIT_API_AVAILABLE
        var opened = await dispatcher.EnqueueAsync("openDocument", context =>
        {
            var ui = context.NativeUiApplication as UIApplication
                ?? throw new InvalidOperationException("Revit UI application is unavailable.");
            ui.OpenAndActivateDocument(full);
            return new OpenRevitDocumentResponse(true);
        }, cancellationToken).ConfigureAwait(false);
        return new(request.Id, true, JsonSerializer.Serialize(opened, ReviteerJsonContext.Default.OpenRevitDocumentResponse));
#else
        return new(request.Id, true, JsonSerializer.Serialize(
            new OpenRevitDocumentResponse(false, "Revit API is unavailable for this build."),
            ReviteerJsonContext.Default.OpenRevitDocumentResponse));
#endif
    }
}
