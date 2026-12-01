using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Reviteer.RevitBridge.Features.SheetPacking;

public static class SheetPackingRegistration
{
    public static IServiceCollection AddSheetPacking(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<ISheetPackingPlanner, SheetPackingPlanner>();
#if REVIT_API_AVAILABLE
        services.TryAddTransient<RevitSheetPackingAdapter>();
#endif
        return services;
    }
}
