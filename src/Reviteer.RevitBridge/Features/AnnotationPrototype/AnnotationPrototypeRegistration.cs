using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Reviteer.RevitBridge.Features.AnnotationPrototype;

/// <summary>
/// Dependency injection registration for the AnnotationPrototype vertical slice.
/// </summary>
public static class AnnotationPrototypeRegistration
{
    /// <summary>
    /// Registers the pure geometric chained dimension line builder and collision-checked tag placer
    /// so they can execute headlessly in tests and planning stages.
    /// </summary>
    public static IServiceCollection AddAnnotationPrototype(
        this IServiceCollection services,
        Action<AnnotationPrototypeOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        var options = new AnnotationPrototypeOptions();
        configure?.Invoke(options);
        options.Validate();

        services.AddLogging();
        services.TryAddSingleton(options);
        services.TryAddSingleton<IChainedDimensionLineBuilder, ChainedDimensionLineBuilder>();
        services.TryAddSingleton<ICollisionCheckedTagPlacer, CollisionCheckedTagPlacer>();

        return services;
    }

#if REVIT_API_AVAILABLE
    /// <summary>
    /// Registers <see cref="AddAnnotationPrototype"/> together with the live Revit API adapter
    /// (<see cref="RevitAnnotationAdapter"/>).
    /// </summary>
    public static IServiceCollection AddRevitAnnotationPrototype(
        this IServiceCollection services,
        Action<AnnotationPrototypeOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddAnnotationPrototype(configure);
        services.TryAddSingleton<RevitAnnotationAdapter>();

        return services;
    }
#endif
}
