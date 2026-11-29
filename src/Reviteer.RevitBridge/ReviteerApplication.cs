#if REVIT_API_AVAILABLE
using Autodesk.Revit.UI;
using Microsoft.Extensions.DependencyInjection;
using Reviteer.RevitBridge.Features.ExecutionHost;
using Reviteer.RevitBridge.Features.NamedPipeServer;

namespace Reviteer.RevitBridge;

public sealed class ReviteerApplication : IExternalApplication
{
    private ServiceProvider? services;

    public Result OnStartup(UIControlledApplication application)
    {
        try
        {
            var registrations = new ServiceCollection();
            registrations.AddRevitExecutionHost().AddNamedPipeServer();
            services = registrations.BuildServiceProvider();
            services.GetRequiredService<RevitExecutionHostSession>().Initialize(application);
            services.GetRequiredService<RevitNamedPipeServer>().StartAsync().GetAwaiter().GetResult();
            return Result.Succeeded;
        }
        catch
        {
            DisposeServices();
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
        catch { return Result.Failed; }
    }

    private void DisposeServices()
    {
        if (services is null) return;
        services.GetService<RevitExecutionHostSession>()?.Dispose();
        services.DisposeAsync().AsTask().GetAwaiter().GetResult();
        services = null;
    }
}
#endif
