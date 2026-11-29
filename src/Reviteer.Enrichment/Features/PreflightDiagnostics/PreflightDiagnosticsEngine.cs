using Microsoft.Extensions.DependencyInjection;
using Reviteer.Contracts;
using Reviteer.Enrichment.Features.DeterministicMapping;

namespace Reviteer.Enrichment.Features.PreflightDiagnostics;

public enum PreflightSeverity { Green, Amber }

public static class PreflightReasonCodes
{
    public const string Ready = "READY";
    public const string UnmappedLayer = "UNMAPPED_LAYER";
    public const string FallbackFamily = "FALLBACK_FAMILY";
    public const string AmbiguousMapping = "AMBIGUOUS_MAPPING";
    public const string Deviation = "DEVIATION";
}

public sealed record SuggestedRemapping(string Category, string Family);
public sealed record PreflightElement(CadEntity Entity, LayerMappingResult Mapping,
    IReadOnlyList<SuggestedRemapping>? SuggestedRemappings = null,
    bool IsAmbiguous = false, bool HasDeviation = false, HeightSourceTier? HeightSource = null);
public sealed record PreflightDiagnostic(string ElementId, PreflightSeverity Severity, string ReasonCode,
    IReadOnlyList<SuggestedRemapping> SuggestedRemappings, HeightSourceTier? HeightSource = null);

public interface IPreflightDiagnosticsEngine
{
    Task<IReadOnlyList<PreflightDiagnostic>> DiagnoseAsync(
        IEnumerable<PreflightElement> elements, CancellationToken cancellationToken = default);
}

public sealed class PreflightDiagnosticsEngine : IPreflightDiagnosticsEngine
{
    public Task<IReadOnlyList<PreflightDiagnostic>> DiagnoseAsync(
        IEnumerable<PreflightElement> elements, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(elements);
        return Task.Run<IReadOnlyList<PreflightDiagnostic>>(() => Diagnose(elements, cancellationToken), cancellationToken);
    }

    private static IReadOnlyList<PreflightDiagnostic> Diagnose(
        IEnumerable<PreflightElement> elements, CancellationToken cancellationToken)
    {
        var results = new List<PreflightDiagnostic>();
        foreach (var element in elements)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(element);
            ArgumentNullException.ThrowIfNull(element.Entity);
            ArgumentNullException.ThrowIfNull(element.Mapping);
            ArgumentException.ThrowIfNullOrWhiteSpace(element.Entity.Id);
            if (!string.Equals(element.Entity.Layer, element.Mapping.Layer, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("The mapping must belong to the element's layer.", nameof(elements));

            var suggestions = element.SuggestedRemappings?.ToArray() ?? [];
            void Add(string code) => results.Add(new(element.Entity.Id, PreflightSeverity.Amber, code, suggestions, element.HeightSource));
            var start = results.Count;
            if (element.Mapping.IsUnmapped) Add(PreflightReasonCodes.UnmappedLayer);
            else if (element.Mapping.UsesFallbackFamily) Add(PreflightReasonCodes.FallbackFamily);
            if (element.IsAmbiguous) Add(PreflightReasonCodes.AmbiguousMapping);
            if (element.HasDeviation) Add(PreflightReasonCodes.Deviation);
            if (results.Count == start)
                results.Add(new(element.Entity.Id, PreflightSeverity.Green, PreflightReasonCodes.Ready, [], element.HeightSource));
        }
        return results;
    }
}

public static class PreflightDiagnosticsRegistration
{
    public static IServiceCollection AddPreflightDiagnostics(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return services.AddSingleton<IPreflightDiagnosticsEngine, PreflightDiagnosticsEngine>();
    }
}
