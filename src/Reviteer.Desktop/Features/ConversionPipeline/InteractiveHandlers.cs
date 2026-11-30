using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Photino.NET;
using Reviteer.Contracts;
using Reviteer.Desktop.Features.DesktopSettings;
using Reviteer.Desktop.Features.Health;
using Reviteer.Desktop.Features.RevitIpc;
using Reviteer.Standards.Features.ProfileLoader;

namespace Reviteer.Desktop.Features.ConversionPipeline;

public interface ICadPicker
{
    Task<string[]> PickAsync();
    Task<string[]> PickAsync(string? initialDirectory) => PickAsync();
}

public sealed class NativeCadPicker : ICadPicker
{
    public PhotinoWindow? Window { private get; set; }
    public Task<string[]> PickAsync() => PickAsync(null);
    public Task<string[]> PickAsync(string? initialDirectory) =>
        (Window ?? throw new InvalidOperationException("Window is not ready."))
        .ShowOpenFileAsync("Select CAD files", initialDirectory ?? string.Empty, true, [("CAD files", ["*.dwg", "*.dxf"])]);
}

public sealed partial class BrowseCadHandler(
    ICadPicker picker,
    TrustedPathGuard guard,
    IDesktopSettingsStore? settingsStore = null,
    ILogger<BrowseCadHandler>? logger = null) : IIpcRequestHandler
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    public string Method => "files.browseCad";
    public async Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        var initialDirectory = settingsStore is null
            ? null
            : await settingsStore.GetInitialCadDirectoryAsync(cancellationToken).ConfigureAwait(false);
        var selected = await picker.PickAsync(initialDirectory).ConfigureAwait(false) ?? [];
        if (selected.Length == 0)
        {
            return new(request.Id, true, "[]");
        }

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

        if (settingsStore is not null && files.Length > 0)
        {
            var selectedDirectory = Path.GetDirectoryName(files[0].path);
            if (!string.IsNullOrWhiteSpace(selectedDirectory))
            {
                try
                {
                    await settingsStore.SaveLastCadDirectoryAsync(selectedDirectory, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    if (logger is not null)
                    {
                        LogSettingsPersistFailed(logger, ex, selectedDirectory);
                    }
                }
            }
        }

        return new(request.Id, true, JsonSerializer.Serialize(files, Options));
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to persist last CAD directory '{DirectoryPath}'.")]
    private static partial void LogSettingsPersistFailed(ILogger logger, Exception ex, string directoryPath);
}

public sealed class ProfileCatalog(
    IEnumerable<string> roots,
    IFirmProfileLoader loader,
    TrustedPathGuard guard,
    IEnumerable<string>? templateRoots = null)
{
    public async Task<object[]> ListAsync(CancellationToken token)
    {
        var resolvedTemplate = ResolveDefaultTemplate();
        var templateName = resolvedTemplate is null ? "" : Path.GetFileName(resolvedTemplate);
        var result = new List<object>();
        foreach (var root in roots)
        {
            foreach (var path in Directory.EnumerateFiles(root, "*.json").Order(StringComparer.OrdinalIgnoreCase))
            {
                token.ThrowIfCancellationRequested();
                var validated = guard.Validate(path, PipelineFileRole.Profile);
                await using var stream = new FileStream(validated, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous);
                var profile = await loader.LoadAsync(stream, token).ConfigureAwait(false);
                result.Add(new { id = validated, path = validated, profile, units = "mm", templateName, templatePath = resolvedTemplate, revitTarget = "Revit 2027" });
            }
        }
        return result.ToArray();
    }

    private string? ResolveDefaultTemplate()
    {
        if (templateRoots is null) return null;
        var candidates = new List<string>();
        foreach (var root in templateRoots)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) continue;
            var starter = Path.Combine(root, "reviteer-starter-metric.rte");
            if (File.Exists(starter)) candidates.Add(starter);
            foreach (var file in Directory.EnumerateFiles(root, "*.rte", SearchOption.TopDirectoryOnly).Order(StringComparer.OrdinalIgnoreCase))
            {
                if (!candidates.Contains(file, StringComparer.OrdinalIgnoreCase)) candidates.Add(file);
            }
            var enuMetric = Path.Combine(root, "Default_M_ENU.rte");
            if (File.Exists(enuMetric) && !candidates.Contains(enuMetric, StringComparer.OrdinalIgnoreCase)) candidates.Add(enuMetric);
            var gbrMetric = Path.Combine(root, "English", "DefaultGBRENU.rte");
            if (File.Exists(gbrMetric) && !candidates.Contains(gbrMetric, StringComparer.OrdinalIgnoreCase)) candidates.Add(gbrMetric);
        }

        foreach (var candidate in candidates)
        {
            try
            {
                var info = new FileInfo(candidate);
                if (!info.Exists || info.Length == 0) continue;
                return guard.Validate(candidate, PipelineFileRole.Template);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or FileNotFoundException or DirectoryNotFoundException)
            {
                // Skip unverified or outside-root candidates.
            }
        }
        return null;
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

public sealed class OpenInRevitHandler(TrustedPathGuard guard, IRevitIpcClient bridge) : IIpcRequestHandler
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    public string Method => "files.openInRevit";

    public async Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.Deserialize<OpenRevitDocumentRequest>(request.PayloadJson ?? "null", Options)
            ?? throw new JsonException("Path payload is required.");
        var validated = guard.Validate(payload.Path, PipelineFileRole.Output);
        if (!File.Exists(validated))
        {
            return new(request.Id, false, Error: $"Output file not found: {validated}");
        }

        try
        {
            var response = await bridge.SendCommandAsync(
                "openDocument",
                new OpenRevitDocumentRequest(validated),
                ReviteerJsonContext.Default.OpenRevitDocumentRequest,
                ReviteerJsonContext.Default.OpenRevitDocumentResponse,
                cancellationToken).ConfigureAwait(false);
            if (response?.Opened == true)
            {
                return new(request.Id, true, "true");
            }
        }
        catch (TimeoutException)
        {
            // Revit pipe is not connected; fall back to launching Revit.exe directly.
        }

        var revitExe = FindRevitExecutable();
        if (revitExe is null)
        {
            return new(request.Id, false, Error: "Revit is not connected and Revit.exe could not be located.");
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = revitExe,
            UseShellExecute = false
        };
        startInfo.ArgumentList.Add(validated);
        using var process = Process.Start(startInfo);
        if (process is null)
        {
            return new(request.Id, false, Error: "Failed to launch Revit.");
        }

        return new(request.Id, true, "true");
    }

    private static string? FindRevitExecutable()
    {
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        foreach (var year in new[] { "2027", "2026", "2025" })
        {
            var candidate = Path.Combine(programFiles, "Autodesk", $"Revit {year}", "Revit.exe");
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }
}
