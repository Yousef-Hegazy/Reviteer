using System.Diagnostics;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Reviteer.Contracts;
using Reviteer.Desktop.Features.Health;
using Reviteer.Ingestion.Features.FallbackChain;

namespace Reviteer.Desktop.Features.EnvironmentHealth;

public sealed class EnvironmentHealthService(LocalFallbackDetector detector)
{
    private readonly Channel<string> progress = Channel.CreateUnbounded<string>();
    private readonly object gate = new();
    private Task? install;
    private string status = "idle";
    private string? stage;
    private EnvironmentHealthStatus? health;

    public async Task<EnvironmentHealthStatus> DetectAsync(CancellationToken token = default)
    {
        var converters = await detector.DetectAsync(token).ConfigureAwait(false);
        var winget = await Task.Run(FindWinget, token).ConfigureAwait(false);
        return new(converters.Any(c => c.Kind == ConverterKind.AutoCad), converters.Any(c => c.Kind == ConverterKind.Oda), winget is not null);
    }

    public void Start()
    {
        lock (gate)
        {
            if (install is { IsCompleted: false }) return;
            while (progress.Reader.TryRead(out _)) { }
            status = "running";
            stage = null;
            health = null;
            install = Task.Run(InstallAsync);
        }
    }

    public EnvironmentInstallSnapshot Poll()
    {
        lock (gate)
        {
            var items = new List<string>();
            while (progress.Reader.TryRead(out var item)) { stage = item; items.Add(item); }
            if (items.Count == 0 && status == "running" && stage is not null) items.Add(stage);
            return new(status, items, health);
        }
    }

    private async Task InstallAsync()
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            var winget = FindWinget();
            if (winget is null)
            {
                progress.Writer.TryWrite("bootstrap");
                var powershell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
                var repair = CreateCommand(powershell, "-NoProfile", "-NonInteractive", "-Command", "Import-Module Microsoft.WinGet.Client -ErrorAction Stop; Repair-WinGetPackageManager -ErrorAction Stop");
                if (await RunAsync(repair, timeout.Token).ConfigureAwait(false) != 0 || (winget = FindWinget()) is null)
                    throw new InvalidOperationException("WinGet repair failed.");
            }
            progress.Writer.TryWrite("installing");
            var command = CreateCommand(winget, "install", "-e", "--id", "ODA.ODAFileConverter", "--source", "winget", "--accept-source-agreements", "--accept-package-agreements", "--disable-interactivity");
            if (await RunAsync(command, timeout.Token).ConfigureAwait(false) != 0) throw new InvalidOperationException("Installation failed.");
            var detected = await DetectAsync(timeout.Token).ConfigureAwait(false);
            lock (gate) { health = detected; status = detected.Oda ? "completed" : "failed"; }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException or OperationCanceledException or UnauthorizedAccessException)
        {
            lock (gate) { status = "failed"; }
        }
    }

    public static ProcessStartInfo CreateCommand(string executable, params string[] arguments)
    {
        var info = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        return info;
    }

    private static async Task<int> RunAsync(ProcessStartInfo info, CancellationToken token)
    {
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Process could not start.");
        try { await process.WaitForExitAsync(token).ConfigureAwait(false); }
        catch (OperationCanceledException) { try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } throw; }
        return process.ExitCode;
    }

    private static string? FindWinget()
    {
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "winget.exe");
        return File.Exists(path) ? path : null;
    }
}

public sealed class EnvironmentStatusHandler(EnvironmentHealthService service) : IIpcRequestHandler
{
    public string Method => "environment.status";
    public async Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken) =>
        new(request.Id, true, JsonSerializer.Serialize(await service.DetectAsync(cancellationToken).ConfigureAwait(false), ReviteerJsonContext.Default.EnvironmentHealthStatus));
}
public sealed class EnvironmentInstallHandler(EnvironmentHealthService service) : IIpcRequestHandler
{
    public string Method => "environment.install";
    public Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        service.Start();
        return Task.FromResult(new IpcResponseEnvelope(request.Id, true));
    }
}
public sealed class EnvironmentPollHandler(EnvironmentHealthService service) : IIpcRequestHandler
{
    public string Method => "environment.poll";
    public Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken) =>
        Task.FromResult(new IpcResponseEnvelope(request.Id, true, JsonSerializer.Serialize(service.Poll(), ReviteerJsonContext.Default.EnvironmentInstallSnapshot)));
}
public static class EnvironmentHealthRegistration
{
    public static IServiceCollection AddEnvironmentHealth(this IServiceCollection services)
    {
        services.AddSingleton(_ => new EnvironmentHealthService(new LocalFallbackDetector()));
        services.AddSingleton<IIpcRequestHandler, EnvironmentStatusHandler>();
        services.AddSingleton<IIpcRequestHandler, EnvironmentInstallHandler>();
        services.AddSingleton<IIpcRequestHandler, EnvironmentPollHandler>();
        return services;
    }
}
