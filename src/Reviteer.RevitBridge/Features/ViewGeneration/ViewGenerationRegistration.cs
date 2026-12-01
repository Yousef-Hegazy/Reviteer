using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Reviteer.RevitBridge.Features.ViewGeneration;

public static class ViewGenerationRegistration
{
    public static IServiceCollection AddViewGeneration(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IViewGenerationPlanner, ViewGenerationPlanner>();
#if REVIT_API_AVAILABLE
        services.TryAddTransient<RevitViewGenerationAdapter>();
#endif
        return services;
    }
}
