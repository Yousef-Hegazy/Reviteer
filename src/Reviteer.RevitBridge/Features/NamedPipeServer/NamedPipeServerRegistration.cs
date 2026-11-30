using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Reviteer.RevitBridge.Features.ExecutionHost;
using Reviteer.RevitBridge.Features.ModelBuilder;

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

        services.AddLogging();
        services.AddExecutionHost();
        services.TryAddTransient<IRevitModelBuildAdapter, RevitModelBuildAdapter>();
        services.TryAddTransient<ModelBuilder.ModelBuilder>();
        services.TryAddSingleton(options);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IRevitPipeCommandHandler, PipePingCommandHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IRevitPipeCommandHandler, PipeBuildModelCommandHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IRevitPipeCommandHandler, PipeOpenDocumentCommandHandler>());
        services.TryAddSingleton<RevitNamedPipeServer>();

        return services;
    }
}
