using System.Text.Json;
using Reviteer.Contracts;
using Reviteer.RevitBridge.Features.ExecutionHost;
#if REVIT_API_AVAILABLE
using Autodesk.Revit.DB;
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
            var uiDoc = ui.OpenAndActivateDocument(full);
            var doc = uiDoc.Document;
            var view3D = new FilteredElementCollector(doc)
                .OfClass(typeof(View3D))
                .Cast<View3D>()
                .Where(v => !v.IsTemplate && !v.IsPerspective)
                .OrderByDescending(v => string.Equals(v.Name, "Reviteer 3D", StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(v => string.Equals(v.Name, "{3D}", StringComparison.OrdinalIgnoreCase))
                .ThenBy(v => v.Id.Value)
                .FirstOrDefault();

            if (view3D is not null && uiDoc.ActiveView?.Id != view3D.Id)
            {
                uiDoc.ActiveView = view3D;
            }

            var activeView = uiDoc.ActiveView;
            return new OpenRevitDocumentResponse(
                Opened: true,
                ActiveViewName: activeView?.Name,
                Is3DView: activeView is View3D);
        }, cancellationToken).ConfigureAwait(false);
        return new(request.Id, true, JsonSerializer.Serialize(opened, ReviteerJsonContext.Default.OpenRevitDocumentResponse));
#else
        _ = dispatcher;
        return new(request.Id, true, JsonSerializer.Serialize(
            new OpenRevitDocumentResponse(false, "Revit API is unavailable for this build."),
            ReviteerJsonContext.Default.OpenRevitDocumentResponse));
#endif
    }
}
