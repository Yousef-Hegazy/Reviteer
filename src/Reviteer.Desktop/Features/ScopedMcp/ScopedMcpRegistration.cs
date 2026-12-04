using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Reviteer.Desktop.Features.ScopedMcp;

public static class ScopedMcpRegistration
{
    public static IServiceCollection AddScopedMcpTools(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<IRevitReadinessService, RevitReadinessService>();
        services.TryAddSingleton<McpScopeRegistry>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IScopedMcpTool, ReadinessCheckMcpTool>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IScopedMcpTool, StandardsListMcpTool>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IScopedMcpTool, StandardsGetMcpTool>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IScopedMcpTool, PreflightGetMcpTool>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IScopedMcpTool, MappingProposeMcpTool>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IScopedMcpTool, MappingApplyMcpTool>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IScopedMcpTool, BuildStartMcpTool>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IScopedMcpTool, BuildStatusMcpTool>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IScopedMcpTool, BuildCancelMcpTool>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IScopedMcpTool, ReopenQaMcpTool>());
        services.TryAddSingleton<ScopedMcpToolHost>();
        services.TryAddSingleton<McpJsonRpcServer>();

        return services;
    }
}
