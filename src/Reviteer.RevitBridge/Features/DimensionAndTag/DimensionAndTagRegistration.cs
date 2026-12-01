using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Reviteer.RevitBridge.Features.AnnotationPrototype;

namespace Reviteer.RevitBridge.Features.DimensionAndTag;

public static class DimensionAndTagRegistration
{
    public static IServiceCollection AddDimensionAndTag(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddAnnotationPrototype();
        services.TryAddSingleton<IDimensionAndTagPlanner, DimensionAndTagPlanner>();
#if REVIT_API_AVAILABLE
        services.TryAddTransient<RevitDimensionAndTagAdapter>();
#endif
        return services;
    }
}
