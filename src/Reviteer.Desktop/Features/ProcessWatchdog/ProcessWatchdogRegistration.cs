using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Photino.NET;
using Reviteer.Contracts;
using Reviteer.Desktop.Features.Health;

namespace Reviteer.Desktop.Features.ProcessWatchdog;

public static class ProcessWatchdogRegistration
{
    public static IServiceCollection AddProcessWatchdog(this IServiceCollection services)
    {
        services.AddSingleton<RevitProcessWatchdog>();
        services.AddSingleton<DiagnosticZipExporter>();
        services.AddSingleton<DiagnosticSavePicker>();
        services.AddSingleton<IIpcRequestHandler, RevitRecoveryStatusHandler>();
        services.AddSingleton<IIpcRequestHandler, ExportRevitDiagnosticsHandler>();
        return services;
    }
}

public sealed class DiagnosticSavePicker
{
    private int _open;
    public PhotinoWindow? Window { private get; set; }

    public async Task<string?> PickAsync()
    {
        if (Interlocked.Exchange(ref _open, 1) != 0)
        {
            return null;
        }

        try
        {
            var window = Window ?? throw new InvalidOperationException("Window is not ready.");
            return await window.ShowSaveFileAsync("Save anonymous Revit diagnostics", string.Empty,
                [("ZIP archive", ["*.zip"])]).ConfigureAwait(false);
        }
        finally
        {
            Volatile.Write(ref _open, 0);
        }
    }
}

public sealed class RevitRecoveryStatusHandler(RevitProcessWatchdog watchdog) : IIpcRequestHandler
{
    public string Method => "revit.recoveryStatus";

    public Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        var snapshot = watchdog.Snapshot;
        var guidance = snapshot.State switch
        {
            RevitRecoveryState.ProcessExited => "Reopen Revit and check whether your model was saved before retrying.",
            RevitRecoveryState.HeartbeatTimedOut => "Switch to Revit and check for an open dialog. If Revit still does not respond, close and reopen it, then check your model before retrying.",
            _ => null
        };
        return Task.FromResult(new IpcResponseEnvelope(request.Id, true,
            JsonSerializer.Serialize(new { state = snapshot.State.ToString(), guidance })));
    }
}

public sealed class ExportRevitDiagnosticsHandler(
    RevitProcessWatchdog watchdog, DiagnosticZipExporter exporter, DiagnosticSavePicker picker) : IIpcRequestHandler
{
    public string Method => "revit.exportDiagnostics";

    public async Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        if (request.PayloadJson is not null)
        {
            return new(request.Id, false, Error: "Choose the destination in the Save dialog.");
        }

        var destination = await picker.PickAsync().ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(destination))
        {
            return new(request.Id, true, """{"saved":false}""");
        }

        try
        {
            await exporter.ExportAsync(destination, watchdog.Snapshot, cancellationToken).ConfigureAwait(false);
            return new(request.Id, true, """{"saved":true}""");
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return new(request.Id, false, Error: "The diagnostic archive could not be saved. Choose a new ZIP file in a writable folder.");
        }
    }
}
