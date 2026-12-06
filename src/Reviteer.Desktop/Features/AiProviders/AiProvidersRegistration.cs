using System.Runtime.Versioning;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Reviteer.Desktop.Features.Health;
using Reviteer.Desktop.Features.ScopedMcp;

namespace Reviteer.Desktop.Features.AiProviders;

[SupportedOSPlatform("windows")]
public static class AiProvidersRegistration
{
    public static IServiceCollection AddAiProviders(
        this IServiceCollection services,
        string? profileStorePath = null,
        ManagedAiGatewayOptions? managedOptions = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton(sp => new ProviderProfileStore(
            profileStorePath,
            TimeProvider.System,
            sp.GetService<ILogger<ProviderProfileStore>>()));
        services.TryAddSingleton<AiJobPinRegistry>();
        services.TryAddSingleton<DefaultManagedSessionCredentialProvider>();
        services.TryAddSingleton<IManagedSessionCredentialProvider>(sp =>
            sp.GetRequiredService<DefaultManagedSessionCredentialProvider>());
        services.TryAddSingleton(managedOptions ?? ManagedDeepSeekGatewayClient.ReadOptionsFromEnvironment());
        services.TryAddSingleton<ManagedAccountService>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IIpcRequestHandler, AuthStatusHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IIpcRequestHandler, AuthSignInHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IIpcRequestHandler, AuthSignOutHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IAiProviderClient, OpenAiCompatibleProviderClient>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IAiProviderClient, ManagedDeepSeekGatewayClient>());
        services.TryAddSingleton<IAiToolExecutor>(sp =>
        {
            var host = sp.GetService<ScopedMcpToolHost>();
            return host is null ? new NullAiToolExecutor() : new ScopedMcpAiToolExecutor(host);
        });
        services.TryAddSingleton<AiResponseTrace>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IIpcRequestHandler, AiTraceStatusHandler>());
        services.TryAddSingleton<AiToolCallingOrchestrator>();
        services.TryAddSingleton<GuidedQuestionService>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IIpcRequestHandler, GuidedQuestionHandler>());

        services.TryAddEnumerable(ServiceDescriptor.Singleton<IIpcRequestHandler, GetAiProviderCatalogHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IIpcRequestHandler, SavePersonalProviderProfileHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IIpcRequestHandler, UpdateProviderProfileSelectionHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IIpcRequestHandler, RotateProviderProfileKeyHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IIpcRequestHandler, RemoveProviderProfileHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IIpcRequestHandler, TestProviderProfileConnectionHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IIpcRequestHandler, PinJobProviderHandler>());

        return services;
    }

    private sealed class NullAiToolExecutor : IAiToolExecutor
    {
        public Task<string> ExecuteToolAsync(string jobId, AiToolCall toolCall, CancellationToken cancellationToken) =>
            Task.FromResult("""{"ok":false,"errorCode":"NO_TOOL_EXECUTOR","errorMessage":"No scoped MCP tool host is registered."}""");
    }
}
