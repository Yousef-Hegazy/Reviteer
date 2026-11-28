#if DEBUG
using System.Diagnostics;
#endif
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

#if DEBUG
        if (TryGetAllowedDevUri(out var devUri))
        {
            window.LoadRawString(
                "<!doctype html><html><body style=\"font-family:system-ui,sans-serif;padding:2rem;\"><h2>Starting Vite dev server...</h2><p>Waiting for <code>http://localhost:5173</code></p></body></html>");
            _ = Task.Run(
                () => WaitForDevServerAndLoadAsync(window, devUri, logger, cts.Token),
                cts.Token);
        }
        else
        {
            LoadProductionIndex(window);
        }
#else
        LoadProductionIndex(window);
#endif

        window.WaitForClose();

        cts.Cancel();
        _ = dispatchTask;
    }

    private static void LoadProductionIndex(PhotinoWindow window)
    {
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
    }

#if DEBUG
    private static bool TryGetAllowedDevUri(out Uri devUri)
    {
        var rawUrl = Environment.GetEnvironmentVariable("REVITEER_DEV_URL");
        if (!string.IsNullOrWhiteSpace(rawUrl)
            && Uri.TryCreate(rawUrl, UriKind.Absolute, out var parsed)
            && string.Equals(parsed.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
            && (string.Equals(parsed.Host, "localhost", StringComparison.OrdinalIgnoreCase)
                || string.Equals(parsed.Host, "127.0.0.1", StringComparison.Ordinal)))
        {
            devUri = parsed;
            return true;
        }

        devUri = null!;
        return false;
    }

    private static async Task WaitForDevServerAndLoadAsync(
        PhotinoWindow window,
        Uri devUri,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        using var httpClient = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(2),
        };

        var deadline = Stopwatch.StartNew();
        var maxWait = TimeSpan.FromSeconds(20);

        while (deadline.Elapsed < maxWait && !cancellationToken.IsCancellationRequested)
        {
            try
            {
                using var response = await httpClient
                    .GetAsync(devUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                    .ConfigureAwait(false);

                if (response.IsSuccessStatusCode)
                {
                    if (!cancellationToken.IsCancellationRequested)
                    {
                        window.Invoke(() => window.Load(devUri));
                    }

                    return;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (HttpRequestException)
            {
                // Vite dev server is not listening yet.
            }
            catch (TaskCanceledException)
            {
                // Per-request timeout while Vite dev server is starting.
            }

            try
            {
                await Task.Delay(250, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }

        if (!cancellationToken.IsCancellationRequested)
        {
            LogDevServerTimeout(logger, devUri.ToString());
            window.Invoke(() => LoadProductionIndex(window));
        }
    }
#endif

    private static void ConfigureServices(IServiceCollection services)
    {
        services.AddLogging(builder => { builder.AddConsole(); });

        services.AddSingleton<IIpcRequestHandler, PingHandler>();
        services.AddSingleton<IpcDispatcher>();
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Unhandled exception in IPC dispatch loop.")]
    private static partial void LogUnhandledDispatchError(ILogger logger, Exception ex);

#if DEBUG
    [LoggerMessage(Level = LogLevel.Warning, Message = "Timed out waiting for Vite dev server at {DevUrl}; falling back to wwwroot/index.html.")]
    private static partial void LogDevServerTimeout(ILogger logger, string devUrl);
#endif
}
