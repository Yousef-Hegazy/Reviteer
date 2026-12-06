using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Reviteer.RevitBridge.Features.ExecutionHost;

public sealed class RevitRuntimeMetadata
{
    public string? RevitVersion { get; set; }
}

/// <summary>
/// Dependency injection registration for the ExecutionHost vertical slice.
/// </summary>
public static class ExecutionHostRegistration
{
    /// <summary>
    /// Registers the Revit-agnostic UI-thread command dispatcher, failure processor,
    /// and dialog suppression services so they can run headlessly in tests and hosts.
    /// </summary>
    public static IServiceCollection AddExecutionHost(
        this IServiceCollection services,
        Action<ExecutionHostOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        var options = new ExecutionHostOptions();
        configure?.Invoke(options);
        options.Validate();

        services.AddLogging();
        services.TryAddSingleton(options);
        services.TryAddSingleton<IFailureCaptureSink, InMemoryFailureCaptureSink>();
        services.TryAddSingleton<IDialogCaptureSink, InMemoryDialogCaptureSink>();
        services.TryAddSingleton<DeferredExternalEventSignal>();
        services.TryAddSingleton<RevitRuntimeMetadata>();
        services.TryAddSingleton<IExternalEventSignal>(sp => sp.GetRequiredService<DeferredExternalEventSignal>());
        services.TryAddSingleton<BuildActivity>();
        services.TryAddSingleton<RevitCommandDispatcher>();
        services.TryAddSingleton<IRevitCommandDispatcher>(sp => sp.GetRequiredService<RevitCommandDispatcher>());
        services.TryAddTransient<RevitFailureProcessor>();
        services.TryAddSingleton<RevitDialogSuppressionPolicy>();

        return services;
    }

#if REVIT_API_AVAILABLE
    /// <summary>
    /// Registers <see cref="AddExecutionHost"/> together with the live Revit API adapters
    /// (<see cref="RevitExternalEventAdapter"/>, <see cref="RevitFailuresPreprocessor"/>,
    /// <see cref="RevitDialogSuppressor"/>, and <see cref="RevitExecutionHostSession"/>).
    /// </summary>
    public static IServiceCollection AddRevitExecutionHost(
        this IServiceCollection services,
        Action<ExecutionHostOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddExecutionHost(configure);
        services.TryAddSingleton<RevitExternalEventAdapter>();
        services.TryAddTransient<RevitFailuresPreprocessor>();
        services.TryAddSingleton<RevitDialogSuppressor>();
        services.TryAddSingleton<RevitExecutionHostSession>();

        return services;
    }
#endif
}
