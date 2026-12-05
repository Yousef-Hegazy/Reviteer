using System.Text.Json;
using Reviteer.Contracts;
using Reviteer.Desktop.Features.Health;

namespace Reviteer.Desktop.Features.ConversionPipeline;

public sealed class BrowseTemplateHandler(NativeCadPicker picker, TrustedPathGuard guard) : IIpcRequestHandler
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    public string Method => "files.browseTemplate";

    public async Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        var selected = await picker.PickTemplateAsync().ConfigureAwait(false);
        if (selected is null)
            return new(request.Id, true, "{\"path\":null}");

        var path = await Task.Run(() =>
        {
            var info = new FileInfo(selected);
            if (!info.Extension.Equals(".rte", StringComparison.OrdinalIgnoreCase) || !info.Exists || info.Length == 0)
                throw new InvalidDataException("Select an existing Revit template.");
            guard.RegisterRoot(PipelineFileRole.Template, info.DirectoryName!);
            return guard.Validate(info.FullName, PipelineFileRole.Template);
        }, cancellationToken).ConfigureAwait(false);

        return new(request.Id, true, JsonSerializer.Serialize(new { path }, Options));
    }
}
