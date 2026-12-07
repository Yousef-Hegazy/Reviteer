using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Photino.NET;
using Reviteer.Contracts;
using Reviteer.Desktop.Features.DesktopSettings;
using Reviteer.Desktop.Features.Health;
using Reviteer.Desktop.Features.RevitIpc;
using Reviteer.Desktop.Features.StandardsIpc;
using Reviteer.Standards.Features.ProfileLoader;

namespace Reviteer.Desktop.Features.ConversionPipeline;

public interface ICadPicker
{
    Task<string[]> PickAsync();
    Task<string[]> PickAsync(string? initialDirectory) => PickAsync();
}

public interface IOutputPicker
{
    Task<string?> PickOutputAsync(string? initialDirectory, string? defaultFileName);
}

public interface IPdfPicker
{
    Task<string?> PickPdfAsync(string? initialDirectory = null);
}

public sealed class NativeCadPicker : ICadPicker, IOutputPicker, IPdfPicker
{
    private int outputDialogOpen;
    public PhotinoWindow? Window { private get; set; }
    public Task<string[]> PickAsync() => PickAsync(null);
    public Task<string[]> PickAsync(string? initialDirectory) =>
        (Window ?? throw new InvalidOperationException("Window is not ready."))
        .ShowOpenFileAsync("Select CAD files", initialDirectory ?? string.Empty, true, [("CAD files", ["*.dwg", "*.dxf"])]);

    public async Task<string?> PickPdfAsync(string? initialDirectory = null)
    {
        var files = await (Window ?? throw new InvalidOperationException("Window is not ready."))
            .ShowOpenFileAsync("Import PDF Standards", initialDirectory ?? string.Empty, false, [("PDF documents", ["*.pdf"])])
            .ConfigureAwait(false);
        return files.Length > 0 ? files[0] : null;
    }

    public async Task<string?> PickTemplateAsync()
    {
        var files = await (Window ?? throw new InvalidOperationException("Window is not ready."))
            .ShowOpenFileAsync("Select Revit template", string.Empty, false, [("Revit templates", ["*.rte"])])
            .ConfigureAwait(false);
        return files.Length > 0 ? files[0] : null;
    }

    public async Task<string?> PickOutputAsync(string? initialDirectory, string? defaultFileName)
    {
        var window = Window ?? throw new InvalidOperationException("Window is not ready.");
        if (Interlocked.Exchange(ref outputDialogOpen, 1) != 0)
        {
            throw new InvalidOperationException("Save As dialog is already open.");
        }

        try
        {
            var fileName = string.IsNullOrWhiteSpace(defaultFileName)
                ? "Reviteer_Model.rvt"
                : Path.GetFileName(defaultFileName);

            if (OperatingSystem.IsWindows())
            {
                return await Task.Run(() =>
                {
                    string? selected = null;
                    Exception? failure = null;
                    window.Invoke(() =>
                    {
                        try
                        {
                            var ownerHandle = window.WindowHandle;
                            if (ownerHandle == IntPtr.Zero)
                            {
                                throw new InvalidOperationException("Window handle is not ready.");
                            }

                            selected = NativeSaveFileDialog.Show(ownerHandle, "Save Revit model as", initialDirectory, fileName);
                        }
                        catch (Exception ex)
                        {
                            failure = ex;
                        }
                    });
                    if (failure is not null)
                    {
                        throw failure;
                    }

                    return selected;
                }).ConfigureAwait(false);
            }

            var folder = NativeSaveFileDialog.ResolveExistingDirectory(initialDirectory) ?? string.Empty;
            return await window.ShowSaveFileAsync("Save Revit model as", folder, [("Revit Project", ["*.rvt"])]).ConfigureAwait(false);
        }
        finally
        {
            Interlocked.Exchange(ref outputDialogOpen, 0);
        }
    }
}

public static class OutputPathResolver
{
    /// <summary>
    /// Simplified never asks about an existing output: the next free readable name is used instead
    /// (<c>Drawing.rvt</c> -> <c>Drawing (2).rvt</c>) and an existing file is never overwritten (GUIDE-06).
    /// </summary>
    public static string NextFreePath(string outputPath, Func<string, string> validate, Func<string, bool>? exists = null)
    {
        exists ??= File.Exists;
        if (!exists(outputPath)) return outputPath;
        var directory = Path.GetDirectoryName(outputPath) ?? throw new InvalidDataException("Invalid output directory.");
        var stem = Path.GetFileNameWithoutExtension(outputPath);
        var extension = Path.GetExtension(outputPath);
        for (var suffix = 2; suffix < 10_000; suffix++)
        {
            var candidate = validate(Path.Combine(directory, $"{stem} ({suffix}){extension}"));
            if (!exists(candidate)) return candidate;
        }

        throw new InvalidOperationException("No free output name is available.");
    }

    /// <summary>
    /// <paramref name="OutputPath"/> is stable per CAD set (<c>{stem}.rvt</c>) so repeated runs target the same model.
    /// <paramref name="DefaultOutputExists"/> tells the UI to ask Overwrite / Save as new / Change folder.
    /// <paramref name="AutoRenamedFrom"/> is only set when the caller explicitly asked for a new file.
    /// </summary>
    public sealed record Resolution(string OutputPath, bool DefaultOutputExists, string? AutoRenamedFrom);

    public static Resolution ResolveForCadPaths(IReadOnlyList<string> cadPaths, TrustedPathGuard guard, bool saveAsNew = false)
    {
        if (cadPaths is null || cadPaths.Count == 0)
        {
            throw new ArgumentException("At least one CAD file is required.", nameof(cadPaths));
        }

        var validated = cadPaths.Select(p => guard.Validate(p, PipelineFileRole.Cad)).ToArray();
        var primary = validated.FirstOrDefault(p => !Path.GetFileName(p).Contains("xref", StringComparison.OrdinalIgnoreCase))
            ?? validated[0];
        var directory = Path.GetDirectoryName(primary) ?? throw new InvalidDataException("Invalid CAD directory.");
        var stem = Path.GetFileNameWithoutExtension(primary);
        guard.RegisterRoot(PipelineFileRole.Output, directory);

        var defaultPath = guard.Validate(Path.Combine(directory, $"{stem}.rvt"), PipelineFileRole.Output);
        var exists = File.Exists(defaultPath);
        if (!saveAsNew || !exists)
        {
            return new Resolution(defaultPath, exists, AutoRenamedFrom: null);
        }

        var candidate = guard.Validate(Path.Combine(directory, $"{stem}_reviteer.rvt"), PipelineFileRole.Output);
        var suffix = 2;
        while (File.Exists(candidate))
        {
            candidate = guard.Validate(Path.Combine(directory, $"{stem}_reviteer_{suffix}.rvt"), PipelineFileRole.Output);
            suffix++;
        }

        return new Resolution(candidate, DefaultOutputExists: true, AutoRenamedFrom: defaultPath);
    }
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

        var (files, resolution) = await Task.Run(() =>
        {
            var items = selected.Select(path =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var directory = Path.GetDirectoryName(path) ?? throw new InvalidDataException("Invalid selection.");
                guard.RegisterFile(PipelineFileRole.Cad, path);
                guard.RegisterRoot(PipelineFileRole.Output, directory);
                var validated = guard.Validate(path, PipelineFileRole.Cad);
                var file = new FileInfo(validated);
                return new { name = file.Name, path = validated, sizeBytes = file.Length };
            }).ToArray();

            var resolved = OutputPathResolver.ResolveForCadPaths(items.Select(i => i.path).ToArray(), guard);
            return (items, resolved);
        }, cancellationToken).ConfigureAwait(false);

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

        var payload = files.Select((f, idx) => new
        {
            f.name,
            f.path,
            f.sizeBytes,
            suggestedOutputPath = idx == 0 ? resolution.OutputPath : null,
            autoRenamedFrom = idx == 0 ? resolution.AutoRenamedFrom : null,
            outputExists = idx == 0 && resolution.DefaultOutputExists
        }).ToArray();
        return new(request.Id, true, JsonSerializer.Serialize(payload, Options));
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to persist last CAD directory '{DirectoryPath}'.")]
    private static partial void LogSettingsPersistFailed(ILogger logger, Exception ex, string directoryPath);
}

public sealed record ResolveOutputPathRequest(IReadOnlyList<string> CadPaths, bool SaveAsNew = false);

public sealed class ResolveOutputPathHandler(TrustedPathGuard guard) : IIpcRequestHandler
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    public string Method => "files.resolveOutputPath";

    public async Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.Deserialize<ResolveOutputPathRequest>(request.PayloadJson ?? "null", Options)
            ?? throw new JsonException("CAD paths payload is required.");
        var resolution = await Task.Run(() => OutputPathResolver.ResolveForCadPaths(payload.CadPaths, guard, payload.SaveAsNew), cancellationToken)
            .ConfigureAwait(false);
        return new(request.Id, true, JsonSerializer.Serialize(resolution, Options));
    }
}

public sealed record BrowseOutputRequest(string? CurrentOutputPath = null);

public sealed class BrowseOutputHandler(IOutputPicker picker, TrustedPathGuard guard) : IIpcRequestHandler
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    public string Method => "files.browseOutput";

    public async Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        var payload = string.IsNullOrWhiteSpace(request.PayloadJson)
            ? null
            : JsonSerializer.Deserialize<BrowseOutputRequest>(request.PayloadJson, Options);
        var initialDir = !string.IsNullOrWhiteSpace(payload?.CurrentOutputPath) && Path.IsPathFullyQualified(payload.CurrentOutputPath)
            ? Path.GetDirectoryName(payload.CurrentOutputPath)
            : null;
        var defaultName = !string.IsNullOrWhiteSpace(payload?.CurrentOutputPath)
            ? Path.GetFileName(payload.CurrentOutputPath)
            : "Reviteer_Model.rvt";

        var selected = await picker.PickOutputAsync(initialDir, defaultName).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(selected))
        {
            return new(request.Id, true, "null");
        }

        var result = await Task.Run(() =>
        {
            var directory = Path.GetDirectoryName(selected) ?? throw new InvalidDataException("Invalid output selection.");
            guard.RegisterRoot(PipelineFileRole.Output, directory);
            var validated = guard.Validate(selected, PipelineFileRole.Output);
            return new { path = validated, exists = File.Exists(validated) };
        }, cancellationToken).ConfigureAwait(false);

        return new(request.Id, true, JsonSerializer.Serialize(result, Options));
    }
}

public sealed class ProfileCatalog(
    IEnumerable<string> roots,
    IFirmProfileLoader loader,
    TrustedPathGuard guard,
    IEnumerable<string>? templateRoots = null,
    StandardsProfileStore? standards = null,
    RevitTemplateLibrary? templates = null)
{
    public async Task<object[]> ListAsync(CancellationToken token)
    {
        var resolvedTemplate = (templates is null ? null : await templates.SelectedPathAsync(token).ConfigureAwait(false))
            ?? ResolveDefaultTemplate();
        var templateName = resolvedTemplate is null ? "" : Path.GetFileName(resolvedTemplate);
        if (standards is not null)
        {
            var items = await standards.ListForConversionAsync(token).ConfigureAwait(false);
            return items.Select(entry => (object)new
            {
                id = entry.Item.IsReadOnlyPreset ? entry.Item.Id : entry.Path,
                path = entry.Path,
                profile = entry.Item.Profile,
                units = "mm",
                templateName,
                templatePath = resolvedTemplate,
                revitTarget = "Revit 2027"
            }).ToArray();
        }

        var result = new List<object>();
        foreach (var root in roots)
        {
            foreach (var path in Directory.EnumerateFiles(root, "*.reviteer-profile.json").Order(StringComparer.OrdinalIgnoreCase))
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
                return new(request.Id, true, JsonSerializer.Serialize(response, ReviteerJsonContext.Default.OpenRevitDocumentResponse));
            }
        }
        catch (Exception ex) when (RevitIpcFailureClassifier.IsUnavailableFailure(ex) || ex is TimeoutException)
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

        return new(request.Id, true, JsonSerializer.Serialize(
            new OpenRevitDocumentResponse(true, "Launched Revit.", ActiveViewName: null, Is3DView: false),
            ReviteerJsonContext.Default.OpenRevitDocumentResponse));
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
