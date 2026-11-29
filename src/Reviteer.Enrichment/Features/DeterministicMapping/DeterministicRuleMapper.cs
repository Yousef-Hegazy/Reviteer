using Microsoft.Extensions.DependencyInjection;
using Reviteer.Contracts;
using Reviteer.Standards.Features.ProfileLoader;

namespace Reviteer.Enrichment.Features.DeterministicMapping;

public sealed record LayerMappingResult(string Layer, string Category, string Family, bool IsUnmapped, bool UsesFallbackFamily);

public interface IDeterministicRuleMapper
{
    IReadOnlyList<LayerMappingResult> Map(FirmProfile profile, IEnumerable<string> layers);
}

public sealed class DeterministicRuleMapper : IDeterministicRuleMapper
{
    public IReadOnlyList<LayerMappingResult> Map(FirmProfile profile, IEnumerable<string> layers)
    {
        ArgumentNullException.ThrowIfNull(layers);
        FirmProfileValidator.Validate(profile);
        var rules = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (category, names) in FirmProfileValidator.GetMappings(profile.LayerMappings))
        {
            if (names is null) continue;
            foreach (var name in names) rules.Add(name, category);
        }
        var families = new Dictionary<string, string>(profile.FamilyBindings, StringComparer.OrdinalIgnoreCase);
        return layers.Select(layer =>
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(layer);
            var matched = rules.TryGetValue(layer, out var category);
            var hasFamily = matched && families.TryGetValue(category!, out _);
            return new LayerMappingResult(layer, category ?? "Unmapped",
                hasFamily ? families[category!] : profile.FallbackFamily, !matched, !hasFamily);
        }).OrderBy(result => result.Layer, StringComparer.OrdinalIgnoreCase)
          .ThenBy(result => result.Layer, StringComparer.Ordinal).ToArray();
    }
}

public static class DeterministicMappingRegistration
{
    public static IServiceCollection AddDeterministicMapping(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return services.AddSingleton<IDeterministicRuleMapper, DeterministicRuleMapper>();
    }
}
