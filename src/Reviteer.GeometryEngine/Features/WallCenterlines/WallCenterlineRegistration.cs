using Microsoft.Extensions.DependencyInjection;

namespace Reviteer.GeometryEngine.Features.WallCenterlines;

public static class WallCenterlineRegistration
{
    public static IServiceCollection AddWallCenterlines(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return services.AddSingleton<WallCenterlineSolver>();
    }
}
