using Microsoft.Extensions.DependencyInjection;
using Reviteer.Contracts;
using Reviteer.Standards.Features.ProfileLoader;

namespace Reviteer.Enrichment.Features.DeterministicMapping;

public sealed record LayerMappingResult(string Layer, string Category, string Family, bool IsUnmapped, bool UsesFallbackFamily);

public interface IDeterministicRuleMapper
{
    IReadOnlyList<LayerMappingResult> Map(FirmProfile profile, IEnumerable<string> layers);

    IReadOnlyList<LayerMappingResult> Map(FirmProfile profile, IEnumerable<string> layers,
        IReadOnlyDictionary<string, IReadOnlySet<string>>? entityTypesByLayer) => Map(profile, layers);
}

public sealed class DeterministicRuleMapper : IDeterministicRuleMapper
{
    public IReadOnlyList<LayerMappingResult> Map(FirmProfile profile, IEnumerable<string> layers) =>
        Map(profile, layers, null);

    /// <summary>
    /// Tiers, first match wins: exact name, then wildcard/regex patterns (most specific first), then an
    /// entity-type-aware fallback guess from the layer name when <paramref name="entityTypesByLayer"/> is supplied.
    /// </summary>
    public IReadOnlyList<LayerMappingResult> Map(FirmProfile profile, IEnumerable<string> layers,
        IReadOnlyDictionary<string, IReadOnlySet<string>>? entityTypesByLayer)
    {
        ArgumentNullException.ThrowIfNull(layers);
        FirmProfileValidator.Validate(profile);
        var rules = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var patterns = new List<(LayerNamePattern Pattern, string Category)>();
        foreach (var (category, names) in FirmProfileValidator.GetMappings(profile.LayerMappings))
        {
            if (names is null) continue;
            foreach (var name in names)
            {
                if (LayerNamePattern.IsPattern(name)) patterns.Add((LayerNamePattern.Create(name), category));
                else rules.Add(name, category);
            }
        }
        patterns = patterns.OrderByDescending(item => item.Pattern.Specificity)
            .ThenBy(item => item.Category, StringComparer.Ordinal)
            .ThenBy(item => item.Pattern.Source, StringComparer.Ordinal).ToList();
        var families = new Dictionary<string, string>(profile.FamilyBindings, StringComparer.OrdinalIgnoreCase);
        return layers.Select(layer =>
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(layer);
            var matched = rules.TryGetValue(layer, out var category);
            if (!matched)
            {
                foreach (var (pattern, patternCategory) in patterns)
                {
                    if (!pattern.IsMatch(layer)) continue;
                    category = patternCategory;
                    matched = true;
                    break;
                }
            }
            if (!matched && entityTypesByLayer is not null && entityTypesByLayer.TryGetValue(layer, out var types)
                && FallbackCategory(layer, types) is { } guessed)
            {
                category = guessed;
                matched = true;
            }
            var hasFamily = matched && families.TryGetValue(category!, out _);
            return new LayerMappingResult(layer, category ?? "Unmapped",
                hasFamily ? families[category!] : profile.FallbackFamily, !matched, !hasFamily);
        }).OrderBy(result => result.Layer, StringComparer.OrdinalIgnoreCase)
          .ThenBy(result => result.Layer, StringComparer.Ordinal).ToArray();
    }

    private static string? FallbackCategory(string layer, IReadOnlySet<string> entityTypes)
    {
        bool Any(params string[] kinds) => entityTypes.Any(type => kinds.Contains(type, StringComparer.OrdinalIgnoreCase));
        return LayerSuggestions.Classify(layer) switch
        {
            "Walls" when Any("LINE", "LWPOLYLINE", "POLYLINE", "ARC") => "WallsInterior",
            "Doors" when Any("INSERT", "ARC") => "Doors",
            "Windows" when Any("INSERT", "LINE", "LWPOLYLINE") => "Windows",
            "Columns" when Any("INSERT", "LWPOLYLINE", "POLYLINE", "CIRCLE", "HATCH") => "Columns",
            "Floors" when Any("LWPOLYLINE", "POLYLINE", "HATCH") => "Slabs",
            "Rooms" when Any("TEXT", "MTEXT") => "Rooms",
            _ => null
        };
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
