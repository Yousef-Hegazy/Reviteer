#if REVIT_API_AVAILABLE
using Autodesk.Revit.UI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Reviteer.RevitBridge.Features.ExecutionHost;
using Reviteer.RevitBridge.Features.NamedPipeServer;

namespace Reviteer.RevitBridge;

public sealed class ReviteerApplication : IExternalApplication
{
    private static readonly TimeSpan ShutdownBound = TimeSpan.FromSeconds(2);

    private readonly BridgeFileLoggerProvider fallbackLog = new(BridgeFileLoggerProvider.DefaultLogDirectory);
    private ServiceProvider? services;

    public Result OnStartup(UIControlledApplication application)
    {
        System.Globalization.CultureInfo.DefaultThreadCurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        try
        {
            var registrations = new ServiceCollection();
            registrations.AddRevitExecutionHost().AddNamedPipeServer();
            services = registrations.BuildServiceProvider();
            services.GetRequiredService<RevitExecutionHostSession>().Initialize(application);

            // Start the accept loop off the Revit UI thread; failures are logged, never block startup.
            var server = services.GetRequiredService<RevitNamedPipeServer>();
            var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger<ReviteerApplication>();
            _ = Task.Run(async () =>
            {
                try
                {
                    await server.StartAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "RevitBridge Named Pipe server failed to start.");
                }
            });
            return Result.Succeeded;
        }
        catch (Exception ex)
        {
            fallbackLog.Write($"{DateTime.UtcNow:O} [Error] ReviteerApplication.OnStartup failed:{Environment.NewLine}{ex}");
            DisposeServices();
            TaskDialog.Show(
                "Reviteer",
                $"Reviteer failed to start and is disabled for this session.{Environment.NewLine}"
                + $"Details were written to {BridgeFileLoggerProvider.DefaultLogDirectory}.");
            return Result.Failed;
        }
    }

    public Result OnShutdown(UIControlledApplication application)
    {
        try
        {
            DisposeServices();
            return Result.Succeeded;
        }
        catch (Exception ex)
        {
            fallbackLog.Write($"{DateTime.UtcNow:O} [Error] ReviteerApplication.OnShutdown failed:{Environment.NewLine}{ex}");
            return Result.Failed;
        }
    }

    private void DisposeServices()
    {
        var current = services;
        services = null;
        if (current is null) return;

        current.GetService<RevitExecutionHostSession>()?.Dispose();

        // Bounded wait so closing Revit never hangs on a stuck pipe connection.
        var disposal = Task.Run(() => current.DisposeAsync().AsTask());
        if (!disposal.Wait(ShutdownBound)) // hygiene-ignore: OnShutdown is a sync Revit callback; bounded 2s wait
        {
            fallbackLog.Write($"{DateTime.UtcNow:O} [Warning] RevitBridge shutdown exceeded {ShutdownBound.TotalSeconds:F0}s; continuing.");
        }
    }
}
#endif
