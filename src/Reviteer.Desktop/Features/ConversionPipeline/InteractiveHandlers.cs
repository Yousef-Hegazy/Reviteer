using System.Text.Json;
using Photino.NET;
using Reviteer.Contracts;
using Reviteer.Desktop.Features.Health;
using Reviteer.Standards.Features.ProfileLoader;

namespace Reviteer.Desktop.Features.ConversionPipeline;

public interface ICadPicker
{
    Task<string[]> PickAsync();
}

public sealed class NativeCadPicker : ICadPicker
{
    public PhotinoWindow? Window { private get; set; }
    public Task<string[]> PickAsync() => (Window ?? throw new InvalidOperationException("Window is not ready."))
        .ShowOpenFileAsync("Select CAD files", "", true, [("CAD files", ["*.dwg", "*.dxf"])]);
}

public sealed class BrowseCadHandler(ICadPicker picker, TrustedPathGuard guard) : IIpcRequestHandler
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    public string Method => "files.browseCad";
    public async Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        var selected = await picker.PickAsync().ConfigureAwait(false) ?? [];
        var files = await Task.Run(() => selected.Select(path =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var directory = Path.GetDirectoryName(path) ?? throw new InvalidDataException("Invalid selection.");
            guard.RegisterRoot(PipelineFileRole.Cad, directory);
            guard.RegisterRoot(PipelineFileRole.Output, directory);
            var validated = guard.Validate(path, PipelineFileRole.Cad);
            var file = new FileInfo(validated);
            return new { name = file.Name, path = validated, sizeBytes = file.Length };
        }).ToArray(), cancellationToken).ConfigureAwait(false);
        return new(request.Id, true, JsonSerializer.Serialize(files, Options));
    }
}

public sealed class ProfileCatalog(IEnumerable<string> roots, IFirmProfileLoader loader, TrustedPathGuard guard)
{
    public async Task<object[]> ListAsync(CancellationToken token)
    {
        var result = new List<object>();
        foreach (var root in roots)
        {
            foreach (var path in Directory.EnumerateFiles(root, "*.json").Order(StringComparer.OrdinalIgnoreCase))
            {
                token.ThrowIfCancellationRequested();
                var validated = guard.Validate(path, PipelineFileRole.Profile);
                await using var stream = new FileStream(validated, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous);
                var profile = await loader.LoadAsync(stream, token).ConfigureAwait(false);
                result.Add(new { id = validated, path = validated, profile, units = "mm", templateName = "", templatePath = (string?)null, revitTarget = "Revit 2027" });
            }
        }
        return result.ToArray();
    }
}

public sealed class ListProfilesHandler(ProfileCatalog catalog) : IIpcRequestHandler
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    public string Method => "profiles.list";
    public async Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        var profiles = await Task.Run(() => catalog.ListAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
        return new(request.Id, true, JsonSerializer.Serialize(profiles, Options));
    }
}
