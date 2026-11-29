using System.Text.Json;
using Reviteer.Contracts;

namespace Reviteer.Standards.Features.ProfileLoader;

public static class FirmProfileValidator
{
    public static void Validate(FirmProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (string.IsNullOrWhiteSpace(profile.Name) || profile.Defaults is null || profile.LayerMappings is null
            || profile.FamilyBindings is null || string.IsNullOrWhiteSpace(profile.FallbackFamily))
        {
            throw new JsonException("A profile requires a name, defaults, layer mappings, family bindings and fallback family.");
        }

        foreach (var property in typeof(FirmProfileDefaults).GetProperties())
        {
            var value = (double)property.GetValue(profile.Defaults)!;
            if (!double.IsFinite(value) || value < 0)
            {
                throw new JsonException($"Invalid profile default: {property.Name}.");
            }
        }

        var layers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var categories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (category, names) in GetMappings(profile.LayerMappings))
        {
            categories.Add(category);
            if (names is null) continue;
            foreach (var name in names)
            {
                if (string.IsNullOrWhiteSpace(name) || !layers.Add(name))
                    throw new JsonException($"Invalid or duplicate layer mapping: {name}.");
            }
        }

        var bindings = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (category, family) in profile.FamilyBindings)
        {
            if (!categories.Contains(category) || !bindings.Add(category) || string.IsNullOrWhiteSpace(family))
                throw new JsonException($"Invalid or duplicate family binding: {category}.");
        }
    }

    public static IEnumerable<(string Category, IReadOnlyList<string>? Layers)> GetMappings(FirmProfileLayerMappings mappings)
    {
        ArgumentNullException.ThrowIfNull(mappings);
        return typeof(FirmProfileLayerMappings).GetProperties()
            .OrderBy(property => property.Name, StringComparer.Ordinal)
            .Select(property => (property.Name, (IReadOnlyList<string>?)property.GetValue(mappings)));
    }
}
