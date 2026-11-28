using Microsoft.Extensions.DependencyInjection;

namespace Reviteer.Ingestion.Features.AcadSharpImport;

public static class AcadSharpImportRegistration
{
    public static IServiceCollection AddAcadSharpImport(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return services.AddSingleton<ICadIngestionProvider, AcadSharpIngestionProvider>();
    }
}
