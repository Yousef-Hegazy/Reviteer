using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Reviteer.RevitBridge.Features.DimensionAndTag;
using Reviteer.RevitBridge.Features.ExecutionHost;
using Reviteer.RevitBridge.Features.ModelBuilder;
using Reviteer.RevitBridge.Features.ScheduleGeneration;
using Reviteer.RevitBridge.Features.SheetPacking;
using Reviteer.RevitBridge.Features.ViewGeneration;

namespace Reviteer.RevitBridge.Features.NamedPipeServer;

/// <summary>
/// Dependency injection registration for the NamedPipeServer vertical slice.
/// </summary>
public static class NamedPipeServerRegistration
{
    /// <summary>
    /// Registers the ACL-restricted Named Pipe server and built-in ping command handler.
    /// </summary>
    public static IServiceCollection AddNamedPipeServer(
        this IServiceCollection services,
        Action<NamedPipeServerOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        var options = new NamedPipeServerOptions();
        configure?.Invoke(options);
        options.Validate();

        services.AddLogging(logging => logging.AddProvider(new BridgeFileLoggerProvider(options.LogDirectory)));
        services.AddExecutionHost();
        services.AddViewGeneration();
        services.AddScheduleGeneration();
        services.AddDimensionAndTag();
        services.AddSheetPacking();
        services.TryAddSingleton<RevitRuntimeMetadata>();
        services.TryAddTransient<IRevitModelBuildAdapter, RevitModelBuildAdapter>();
        services.TryAddSingleton<ModelBuildJobLedger>();
        services.TryAddTransient<ModelBuilder.ModelBuilder>();
        services.TryAddSingleton(options);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IRevitPipeCommandHandler, PipePingCommandHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IRevitPipeCommandHandler, PipeHeartbeatCommandHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IRevitPipeCommandHandler, PipeCancelBuildCommandHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IRevitPipeCommandHandler, PipeBuildModelCommandHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IRevitPipeCommandHandler, PipeOpenDocumentCommandHandler>());
        services.TryAddSingleton<RevitNamedPipeServer>();

        return services;
    }
}
