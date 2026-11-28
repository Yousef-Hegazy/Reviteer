using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Photino.NET;
using Reviteer.Desktop.Features.Health;

namespace Reviteer.Desktop;

internal static partial class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        var services = new ServiceCollection();
        ConfigureServices(services);

        using var serviceProvider = services.BuildServiceProvider();
        var dispatcher = serviceProvider.GetRequiredService<IpcDispatcher>();
        var logger = serviceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("Reviteer.Desktop");

        using var cts = new CancellationTokenSource();

        var window = new PhotinoWindow()
            .SetTitle("Reviteer")
            .SetUseOsDefaultSize(false)
            .SetSize(1280, 800)
            .Center();

#if DEBUG
        window.SetDevToolsEnabled(true);
#else
        window.SetDevToolsEnabled(false);
#endif

        window.RegisterWebMessageReceivedHandler((_, message) => { dispatcher.EnqueueRawMessage(message); });

        var dispatchTask = Task.Run(async () =>
        {
            try
            {
                await dispatcher.RunAsync(
                    responseJson => window.SendWebMessage(responseJson),
                    cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Expected on shutdown.
            }
            catch (Exception ex)
            {
                LogUnhandledDispatchError(logger, ex);
            }
        }, cts.Token);

        var indexPath = Path.Combine(AppContext.BaseDirectory, "wwwroot", "index.html");
        if (File.Exists(indexPath))
        {
            window.Load(indexPath);
        }
        else
        {
            window.LoadRawString(
                "<html><body><h1>Reviteer UI not built yet</h1><p>Run npm run build in src/Reviteer.Desktop.UI.</p></body></html>");
        }

        window.WaitForClose();

        cts.Cancel();
        _ = dispatchTask;
    }

    private static void ConfigureServices(IServiceCollection services)
    {
        services.AddLogging(builder => { builder.AddConsole(); });

        services.AddSingleton<IIpcRequestHandler, PingHandler>();
        services.AddSingleton<IpcDispatcher>();
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Unhandled exception in IPC dispatch loop.")]
    private static partial void LogUnhandledDispatchError(ILogger logger, Exception ex);
}
