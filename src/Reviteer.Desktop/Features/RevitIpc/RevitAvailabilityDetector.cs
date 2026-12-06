using System.Diagnostics;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Extensions.Logging;
using Reviteer.Contracts;
using Reviteer.Desktop.Features.Health;

namespace Reviteer.Desktop.Features.RevitIpc;

public static class RevitIpcFailureClassifier
{
    private const string PhaseDataKey = "RevitIpcPhase";
    private const string PhaseConnect = "Connect";
    private const string PhaseAfterDispatch = "AfterDispatch";

    public static void MarkConnectFailure(Exception exception)
    {
        if (!exception.Data.Contains(PhaseDataKey))
        {
            exception.Data[PhaseDataKey] = PhaseConnect;
        }
    }

    public static void MarkAfterDispatchFailure(Exception exception)
    {
        if (!exception.Data.Contains(PhaseDataKey))
        {
            exception.Data[PhaseDataKey] = PhaseAfterDispatch;
        }
    }

    public static bool IsUnavailableFailure(Exception exception)
    {
        if (exception.Data[PhaseDataKey] is string phase)
        {
            return string.Equals(phase, PhaseConnect, StringComparison.Ordinal);
        }

        return exception is TimeoutException ex
            && ex.Message.Contains("connecting to RevitBridge pipe", StringComparison.Ordinal);
    }

    public static bool IsOutcomeUnknownFailure(Exception exception)
    {
        if (exception.Data[PhaseDataKey] is string phase && string.Equals(phase, PhaseAfterDispatch, StringComparison.Ordinal))
        {
            return exception is TimeoutException or IOException or EndOfStreamException or InvalidDataException or RevitIpcException;
        }

        return false;
    }
}

public sealed record RevitAvailabilitySnapshot(
    bool Connected,
    string State,
    bool RevitRunning,
    bool AddinRegistered,
    bool AddinAssemblyPresent,
    IReadOnlyList<string> InstalledVersions,
    string? PreferredVersion,
    string? RevitExecutablePath,
    string? AddinManifestPath);

public sealed class RevitAvailabilityDetector(
    RevitIpcOptions options,
    ILogger<RevitIpcClient> logger,
    Func<CancellationToken, Task<bool>>? pingOverride = null,
    string? programFilesRoot = null,
    string? appDataRoot = null,
    Func<bool>? isRevitRunningOverride = null)
{
    private static readonly string[] SupportedVersions = ["2027", "2026", "2025"];
    private static readonly string[] AddinManifestNames = ["Reviteer.addin", "Reviteer.Dev.addin"];

    public async Task<RevitAvailabilitySnapshot> InspectAsync(CancellationToken cancellationToken = default)
    {
        var connected = await ProbePipeAsync(cancellationToken).ConfigureAwait(false);
        return await Task.Run(() => BuildSnapshot(connected), cancellationToken).ConfigureAwait(false);
    }

    public string? FindRevitExecutable(string? version = null)
    {
        var pf = programFilesRoot ?? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var versions = string.IsNullOrWhiteSpace(version) ? SupportedVersions : [version];
        foreach (var candidateVersion in versions)
        {
            var exe = Path.Combine(pf, "Autodesk", $"Revit {candidateVersion}", "Revit.exe");
            if (File.Exists(exe))
            {
                return exe;
            }
        }

        return null;
    }

    public async Task<(bool Registered, string Message, string? ManifestPath)> TryRegisterAddinAsync(
        string? version = null,
        CancellationToken cancellationToken = default)
    {
        return await Task.Run(() =>
        {
            var pf = programFilesRoot ?? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            var appData = appDataRoot ?? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var targetVersion = version;
            if (string.IsNullOrWhiteSpace(targetVersion))
            {
                targetVersion = SupportedVersions.FirstOrDefault(v =>
                    File.Exists(Path.Combine(pf, "Autodesk", $"Revit {v}", "Revit.exe")));
            }

            if (string.IsNullOrWhiteSpace(targetVersion))
            {
                return (false, "No supported Autodesk Revit installation (2025-2027) was found on this PC.", (string?)null);
            }

            if (IsRevitRunning())
            {
                return (false, "Close Autodesk Revit before registering or updating the Reviteer add-in.", (string?)null);
            }

            var sourceDir = FindPackagedBridgeDirectory(targetVersion);
            if (sourceDir is null)
            {
                return (false, $"Reviteer.RevitBridge.dll for Revit {targetVersion} was not found locally. Run scripts/register-revit-dev.ps1 -Register -RevitVersion {targetVersion}.", (string?)null);
            }

            var addinDir = Path.Combine(appData, "Autodesk", "Revit", "Addins", targetVersion);
            var stageDir = Path.Combine(addinDir, "Reviteer");
            Directory.CreateDirectory(stageDir);

            foreach (var file in Directory.EnumerateFiles(sourceDir))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var name = Path.GetFileName(file);
                if (name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
                    || name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                    || name.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase))
                {
                    File.Copy(file, Path.Combine(stageDir, name), overwrite: true);
                }
            }

            var stagedDll = Path.Combine(stageDir, "Reviteer.RevitBridge.dll");
            var manifestPath = Path.Combine(addinDir, "Reviteer.Dev.addin");
            var doc = new XDocument(
                new XElement("RevitAddIns",
                    new XElement("AddIn",
                        new XAttribute("Type", "Application"),
                        new XElement("Name", "Reviteer Dev"),
                        new XElement("Assembly", stagedDll),
                        new XElement("AddInId", "D2C6B7A4-5E1F-4C3A-9B8D-7A0E4F2C1B65"),
                        new XElement("FullClassName", "Reviteer.RevitBridge.ReviteerApplication"),
                        new XElement("VendorId", "RVTR"),
                        new XElement("VendorDescription", "Reviteer Revit bridge"))));
            doc.Save(manifestPath);
            return (true, $"Registered Reviteer add-in for Revit {targetVersion}. Launch Revit {targetVersion} to connect.", manifestPath);
        }, cancellationToken).ConfigureAwait(false);
    }

    private async Task<bool> ProbePipeAsync(CancellationToken cancellationToken)
    {
        if (pingOverride is not null)
        {
            return await pingOverride(cancellationToken).ConfigureAwait(false);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMilliseconds(750));
        await using var client = new RevitIpcClient(options, logger);
        try
        {
            await client.PingAsync(cancellationToken: timeout.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or RevitIpcException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private RevitAvailabilitySnapshot BuildSnapshot(bool connected)
    {
        var pf = programFilesRoot ?? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var appData = appDataRoot ?? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

        var installed = SupportedVersions
            .Where(v => File.Exists(Path.Combine(pf, "Autodesk", $"Revit {v}", "Revit.exe")))
            .ToArray();
        var preferredVersion = installed.FirstOrDefault();
        var revitExe = preferredVersion is null ? null : Path.Combine(pf, "Autodesk", $"Revit {preferredVersion}", "Revit.exe");
        var revitRunning = isRevitRunningOverride?.Invoke() ?? IsRevitRunning();

        string? manifestPath = null;
        var addinRegistered = false;
        var addinAssemblyPresent = false;
        var checkVersions = preferredVersion is not null ? [preferredVersion] : SupportedVersions;
        foreach (var version in checkVersions)
        {
            var addinDir = Path.Combine(appData, "Autodesk", "Revit", "Addins", version);
            if (!Directory.Exists(addinDir))
            {
                continue;
            }

            foreach (var manifestName in AddinManifestNames)
            {
                var candidate = Path.Combine(addinDir, manifestName);
                if (!File.Exists(candidate))
                {
                    continue;
                }

                manifestPath = candidate;
                addinRegistered = true;
                var assembly = ReadManifestAssemblyPath(candidate);
                if (!string.IsNullOrWhiteSpace(assembly) && File.Exists(assembly))
                {
                    addinAssemblyPresent = true;
                }

                break;
            }

            if (addinRegistered)
            {
                break;
            }
        }

        var state = connected
            ? "connected"
            : installed.Length == 0
                ? "revit_not_installed"
                : !addinRegistered
                    ? "addin_not_registered"
                    : !addinAssemblyPresent
                        ? "addin_assembly_missing"
                        : revitRunning
                            ? "revit_running_addin_unresponsive"
                            : "revit_not_running";

        return new RevitAvailabilitySnapshot(
            Connected: connected,
            State: state,
            RevitRunning: revitRunning,
            AddinRegistered: addinRegistered,
            AddinAssemblyPresent: addinAssemblyPresent,
            InstalledVersions: installed,
            PreferredVersion: preferredVersion,
            RevitExecutablePath: revitExe,
            AddinManifestPath: manifestPath);
    }

    private static bool IsRevitRunning()
    {
        var processes = Process.GetProcessesByName("Revit");
        try
        {
            return processes.Length > 0;
        }
        finally
        {
            foreach (var process in processes)
            {
                process.Dispose();
            }
        }
    }

    private static string? ReadManifestAssemblyPath(string manifestPath)
    {
        try
        {
            using var reader = XmlReader.Create(manifestPath, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
            var doc = XDocument.Load(reader);
            return doc.Descendants("Assembly").FirstOrDefault()?.Value.Trim();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException)
        {
            return null;
        }
    }

    private static string? FindPackagedBridgeDirectory(string version)
    {
        var tfm = int.TryParse(version, out var year) && year >= 2027 ? "net10.0-windows" : "net8.0-windows";
        var baseDir = AppContext.BaseDirectory;
        var candidates = new List<string>
        {
            Path.Combine(baseDir, "RevitAddin", version),
            Path.Combine(baseDir, "revit-addin", version),
            Path.Combine(baseDir, "RevitAddin"),
        };
#if DEBUG
        // Source-tree build output is only probed in developer builds; a packaged app never loads a stray dev add-in.
        candidates.Add(Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "Reviteer.RevitBridge", "bin", "Release", tfm)));
        candidates.Add(Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "Reviteer.RevitBridge", "bin", "Debug", tfm)));
#endif

        return candidates.FirstOrDefault(dir =>
            Directory.Exists(dir) && File.Exists(Path.Combine(dir, "Reviteer.RevitBridge.dll")));
    }
}

public sealed class LaunchRevitHandler(RevitAvailabilityDetector detector) : IIpcRequestHandler
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    public string Method => "revit.launch";

    public async Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        var snapshot = await detector.InspectAsync(cancellationToken).ConfigureAwait(false);
        if (snapshot.RevitRunning)
        {
            return new(request.Id, true, JsonSerializer.Serialize(new { launched = false, alreadyRunning = true, version = snapshot.PreferredVersion }, Options));
        }

        var exe = snapshot.RevitExecutablePath ?? detector.FindRevitExecutable();
        if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
        {
            return new(request.Id, false, Error: "Autodesk Revit executable was not found on this PC.");
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = exe,
            UseShellExecute = false
        };
        using var process = Process.Start(startInfo);
        if (process is null)
        {
            return new(request.Id, false, Error: "Failed to launch Autodesk Revit.");
        }

        return new(request.Id, true, JsonSerializer.Serialize(new { launched = true, alreadyRunning = false, version = snapshot.PreferredVersion }, Options));
    }
}

public sealed class RegisterRevitAddinHandler(RevitAvailabilityDetector detector) : IIpcRequestHandler
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    public string Method => "revit.registerAddin";

    public async Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        var (registered, message, manifestPath) = await detector.TryRegisterAddinAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!registered)
        {
            return new(request.Id, false, Error: message);
        }

        return new(request.Id, true, JsonSerializer.Serialize(new { registered, message, manifestPath }, Options));
    }
}
