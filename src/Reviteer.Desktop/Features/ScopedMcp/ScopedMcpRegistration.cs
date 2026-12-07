using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Reviteer.Desktop.Features.ConversionPipeline;
using Reviteer.Desktop.Features.Health;

namespace Reviteer.Desktop.Features.ScopedMcp;

public static class ScopedMcpRegistration
{
    private const int DrawingToolCount = 7;

    public static IServiceCollection AddScopedMcpTools(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<IRevitReadinessService, RevitReadinessService>();
        services.TryAddSingleton<McpScopeRegistry>();
        services.TryAddSingleton<LocalBuildAuthorityService>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IScopedMcpTool, ReadinessCheckMcpTool>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IScopedMcpTool, StandardsListMcpTool>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IScopedMcpTool, StandardsGetMcpTool>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IScopedMcpTool, PreflightGetMcpTool>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IScopedMcpTool, LayersSummaryMcpTool>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IScopedMcpTool, LayersSampleMcpTool>());
        foreach (var index in Enumerable.Range(0, DrawingToolCount))
            services.AddSingleton<IScopedMcpTool>(sp => DrawingMcpTool.CreateAll(
                sp.GetRequiredService<McpScopeRegistry>(), sp.GetRequiredService<PreviewSession>()).ElementAt(index));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IScopedMcpTool, MappingProposeMcpTool>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IScopedMcpTool, MappingApplyMcpTool>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IScopedMcpTool, BuildStartMcpTool>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IScopedMcpTool, BuildStatusMcpTool>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IScopedMcpTool, BuildCancelMcpTool>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IScopedMcpTool, ReopenQaMcpTool>());
        services.TryAddSingleton<ScopedMcpToolHost>();
        services.TryAddSingleton<McpJsonRpcServer>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IIpcRequestHandler, LocalBuildReviewHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IIpcRequestHandler, LocalBuildApproveHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IIpcRequestHandler, LocalPartialExportConsentHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IIpcRequestHandler, LocalBuildStartHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IIpcRequestHandler, LocalMappingApplyHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IIpcRequestHandler, LocalBuildStatusHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IIpcRequestHandler, LocalBuildCancelHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IIpcRequestHandler, LocalReopenQaHandler>());

        return services;
    }
}
