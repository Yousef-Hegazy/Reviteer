using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Reviteer.Desktop.Features.Health;

namespace Reviteer.Desktop.Features.RevitIpc;

/// <summary>
/// Dependency injection registration for the RevitIpc client vertical slice.
/// </summary>
public static class RevitIpcRegistration
{
    /// <summary>
    /// Registers the async Named Pipe client and Photino "revit.ping" bridge handler.
    /// </summary>
    public static IServiceCollection AddRevitIpc(
        this IServiceCollection services,
        Action<RevitIpcOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        var options = new RevitIpcOptions();
        configure?.Invoke(options);
        options.Validate();

        services.AddLogging();
        services.TryAddSingleton(options);
        services.TryAddSingleton<IRevitIpcClient, RevitIpcClient>();
        services.TryAddSingleton<RevitAvailabilityDetector>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IIpcRequestHandler, RevitPingIpcHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IIpcRequestHandler, RevitStatusHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IIpcRequestHandler, LaunchRevitHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IIpcRequestHandler, RegisterRevitAddinHandler>());

        return services;
    }
}
