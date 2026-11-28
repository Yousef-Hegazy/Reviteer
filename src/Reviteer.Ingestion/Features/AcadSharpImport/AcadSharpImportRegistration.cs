using Microsoft.Extensions.DependencyInjection;
using Reviteer.Ingestion.Features.FallbackChain;

namespace Reviteer.Ingestion.Features.AcadSharpImport;

public static class AcadSharpImportRegistration
{
    public static IServiceCollection AddAcadSharpImport(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return services.AddFallbackChain();
    }
}
