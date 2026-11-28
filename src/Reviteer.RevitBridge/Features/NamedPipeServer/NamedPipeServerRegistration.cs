using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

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
        services.TryAddSingleton(options);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IRevitPipeCommandHandler, PipePingCommandHandler>());
        services.TryAddSingleton<RevitNamedPipeServer>();

        return services;
    }
}
