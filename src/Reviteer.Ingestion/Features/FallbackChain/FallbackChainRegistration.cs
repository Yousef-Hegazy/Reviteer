using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Reviteer.Ingestion.Features.AcadSharpImport;

namespace Reviteer.Ingestion.Features.FallbackChain;

public static class FallbackChainRegistration
{
    public static IServiceCollection AddFallbackChain(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddLogging();
        services.TryAddSingleton<AcadSharpIngestionProvider>();
        services.TryAddSingleton<LocalFallbackDetector>();
        services.TryAddSingleton(sp =>
        {
            WorkspaceCleanup.SweepStale(Path.Combine(Path.GetTempPath(), "Reviteer"), TimeSpan.FromHours(1));
            return new LocalFallbackChain(sp.GetRequiredService<LocalFallbackDetector>(), TimeSpan.FromMinutes(2));
        });
        services.Replace(ServiceDescriptor.Singleton<ICadIngestionProvider>(sp => new FallbackIngestionProvider(
            sp.GetRequiredService<AcadSharpIngestionProvider>(), sp.GetRequiredService<LocalFallbackChain>(), sp.GetRequiredService<ILogger<FallbackIngestionProvider>>())));
        return services;
    }
}
