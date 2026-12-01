using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Reviteer.RevitBridge.Features.ScheduleGeneration;

public static class ScheduleGenerationRegistration
{
    public static IServiceCollection AddScheduleGeneration(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IScheduleGenerationPlanner, ScheduleGenerationPlanner>();
#if REVIT_API_AVAILABLE
        services.TryAddTransient<RevitScheduleGenerationAdapter>();
#endif
        return services;
    }
}
