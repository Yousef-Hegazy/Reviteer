#if DEBUG
using System.Net;
using System.Text.Json;
#endif
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Photino.NET;
using Reviteer.Desktop.Features.AiProviders;
using Reviteer.Desktop.Features.Health;
using Reviteer.Desktop.Features.ConversionPipeline;
using Reviteer.Desktop.Features.DesktopSettings;
using Reviteer.Desktop.Features.EnvironmentHealth;
using Reviteer.Desktop.Features.RevitIpc;
using Reviteer.Desktop.Features.ProcessWatchdog;
using Reviteer.Desktop.Features.ScopedMcp;
using Reviteer.Desktop.Features.StandardsIpc;

namespace Reviteer.Desktop;

public static partial class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        System.Globalization.CultureInfo.DefaultThreadCurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        var crashLog = new CrashLog(CrashLog.DefaultDirectory);
        RegisterCrashHandlers(crashLog);
        // Not `using`: RevitIpcClient is IAsyncDisposable-only, so a sync Dispose() throws at shutdown.
        var serviceProvider = BuildServiceProvider();
        var dispatcher = serviceProvider.GetRequiredService<IpcDispatcher>();
        var logger = serviceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("Reviteer.Desktop");

        using var cts = new CancellationTokenSource();
        // Retention sweep of old AI diagnostic traces; runs off the UI thread and is best effort.
        _ = serviceProvider.GetRequiredService<AiResponseTrace>().SweepAsync(cts.Token);

        var indexPath = Path.Combine(AppContext.BaseDirectory, "wwwroot", "index.html");
        var app = new PhotinoApplication { NotificationsEnabled = false };
        var window = new PhotinoWindow()
            .SetTitle("Reviteer")
            .SetUseOsDefaultSize(false)
            .SetSize(new System.Drawing.Size(1366, 768))
            .Center();

        window.SetGrantBrowserPermissions(false);
#if DEBUG
        window.SetDevToolsEnabled(true);
#else
        window.SetDevToolsEnabled(false);
        window.SetContextMenuEnabled(false);
#endif

        serviceProvider.GetRequiredService<NativeCadPicker>().Window = window;

#if DEBUG
        var devPolicy = new DesktopNavigationPolicy(
            new Uri(indexPath),
            TryGetAllowedDevUri(out var allowedDevUri) ? allowedDevUri : null);
        window.RegisterWebMessageReceivedHandler((_, message) =>
        {
            if (devPolicy.IsApplicationPage(message.Uri) || devPolicy.IsDevOrigin(message.Uri))
                dispatcher.EnqueueRawMessage(message.Message);
        });
#else
        var policy = new DesktopNavigationPolicy(new Uri(indexPath));
        window.RegisterNavigationStartingHandler((_, navigation) => navigation.Cancel = !policy.CanNavigate(navigation.Uri));
        window.RegisterWebMessageReceivedHandler((_, message) =>
        {
            if (policy.IsApplicationPage(message.Uri))
                dispatcher.EnqueueRawMessage(message.Message);
        });
#endif

        serviceProvider.GetRequiredService<DiagnosticSavePicker>().Window = window;
        var watchdog = serviceProvider.GetRequiredService<RevitProcessWatchdog>();
        watchdog.StateChanged += state =>
        {
            if (state is RevitRecoveryState.HeartbeatTimedOut or RevitRecoveryState.ProcessExited)
                LogRevitRecovery(logger, state);
        };
        watchdog.LoopFailed += ex => crashLog.Write("watchdog", ex);
        var watchdogTask = Task.Run(() => watchdog.RunAsync(cts.Token), cts.Token);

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
            window.LoadString(BuildDevSplashHtml(devUri));
        }
        else
        {
            LoadProductionIndex(window, indexPath);
        }
#else
        LoadProductionIndex(window, indexPath);
#endif

        app.Run(window);

        // Cancel active jobs, give the dispatcher and watchdog a bounded time to unwind, then dispose.
        cts.Cancel();
        dispatcher.Complete();
        // Bounded wait on a wait handle (no sync-over-async): jobs unwind after cancellation or we give up.
        ((IAsyncResult)Task.WhenAll(dispatchTask, watchdogTask)).AsyncWaitHandle.WaitOne(ShutdownTimeout);
        ((IAsyncResult)serviceProvider.DisposeAsync().AsTask()).AsyncWaitHandle.WaitOne(ShutdownTimeout);
    }

    private static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(10);

    private static void RegisterCrashHandlers(CrashLog crashLog)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            var path = crashLog.Write("unhandled", e.ExceptionObject as Exception);
            if (e.IsTerminating) CrashLog.ShowRecoveryDialog(path);
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            crashLog.Write("unobserved-task", e.Exception);
            e.SetObserved();
        };
    }

    private static void LoadProductionIndex(PhotinoWindow window, string indexPath)
    {
        if (File.Exists(indexPath))
        {
            window.Load(indexPath);
        }
        else
        {
            window.LoadString(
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

    private static string BuildDevSplashHtml(Uri devUri)
    {
        var devUrlText = WebUtility.HtmlEncode(devUri.ToString());
        var devUrlJs = JsonSerializer.Serialize(devUri.ToString());

        return $$"""
            <!doctype html>
            <html>
            <body style="font-family:system-ui,sans-serif;padding:2rem;color:#111;background:#f8fafc;">
              <h2 id="title">Starting Vite dev server...</h2>
              <p id="status">Waiting for <code>{{devUrlText}}</code></p>
              <button id="retry" type="button" hidden style="padding:0.5rem 1rem;cursor:pointer;">Retry</button>
              <script>
                (function () {
                  const devUrl = {{devUrlJs}};
                  const titleEl = document.getElementById('title');
                  const statusEl = document.getElementById('status');
                  const retryBtn = document.getElementById('retry');
                  const timeoutMs = 20000;
                  const pollIntervalMs = 150;

                  function startPolling() {
                    const deadline = Date.now() + timeoutMs;
                    titleEl.textContent = 'Starting Vite dev server...';
                    statusEl.textContent = 'Waiting for ' + devUrl;
                    retryBtn.hidden = true;

                    function poll() {
                      fetch(devUrl, { mode: 'no-cors', cache: 'no-store' })
                        .then(function () {
                          window.location.replace(devUrl);
                        })
                        .catch(function () {
                          if (Date.now() >= deadline) {
                            titleEl.textContent = 'Vite dev server not responding';
                            statusEl.textContent = 'Vite dev server not responding at ' + devUrl;
                            retryBtn.hidden = false;
                            return;
                          }
                          setTimeout(poll, pollIntervalMs);
                        });
                    }

                    poll();
                  }

                  retryBtn.addEventListener('click', startPolling);
                  startPolling();
                })();
              </script>
            </body>
            </html>
            """;
    }
#endif

    public static ServiceProvider BuildServiceProvider(Action<IServiceCollection>? configureOverrides = null)
    {
        var services = new ServiceCollection();
        ConfigureServices(services);
        configureOverrides?.Invoke(services);
        return services.BuildServiceProvider();
    }

    private static void ConfigureServices(IServiceCollection services)
    {
        services.AddLogging(builder => { builder.AddConsole(); });

        services.AddSingleton<IIpcRequestHandler, PingHandler>();
        services.AddRevitIpc(options => options.RequestTimeout = TimeSpan.FromMinutes(5));
        services.AddProcessWatchdog();
        var roots = new Dictionary<PipelineFileRole, IEnumerable<string>>();
        foreach (var (role, variable) in new[]
        {
            (PipelineFileRole.Cad, "REVITEER_IMPORT_ROOT"),
            (PipelineFileRole.Pdf, "REVITEER_IMPORT_ROOT"),
            (PipelineFileRole.Profile, "REVITEER_PROFILE_ROOT"),
            (PipelineFileRole.Template, "REVITEER_TEMPLATE_ROOT"),
            (PipelineFileRole.Output, "REVITEER_OUTPUT_ROOT")
        })
        {
            var root = Environment.GetEnvironmentVariable(variable);
            if (!string.IsNullOrWhiteSpace(root)) roots[role] = [root];
        }
        var bundledProfiles = Path.Combine(AppContext.BaseDirectory, "Profiles");
        if (Directory.Exists(bundledProfiles))
            roots[PipelineFileRole.Profile] = (roots.GetValueOrDefault(PipelineFileRole.Profile) ?? []).Append(bundledProfiles).ToArray();
        var templateRoots = (roots.GetValueOrDefault(PipelineFileRole.Template) ?? []).ToList();
        var bundledTemplates = Path.Combine(AppContext.BaseDirectory, "templates");
        if (Directory.Exists(bundledTemplates)) templateRoots.Add(bundledTemplates);
        var programDataTemplates = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Autodesk", "RVT 2027", "Templates");
        if (Directory.Exists(programDataTemplates)) templateRoots.Add(programDataTemplates);
        if (templateRoots.Count > 0) roots[PipelineFileRole.Template] = templateRoots.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        services.AddDesktopSettings();
        services.AddConversionPipeline(roots);
        services.AddStandardsIpc();
        services.AddEnvironmentHealth();
        services.AddScopedMcpTools();
        services.AddAiProviders();
        services.AddSingleton<IpcDispatcher>();
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Revit watchdog reported {State}.")]
    private static partial void LogRevitRecovery(ILogger logger, RevitRecoveryState state);

    [LoggerMessage(Level = LogLevel.Error, Message = "Unhandled exception in IPC dispatch loop.")]
    private static partial void LogUnhandledDispatchError(ILogger logger, Exception ex);
}
