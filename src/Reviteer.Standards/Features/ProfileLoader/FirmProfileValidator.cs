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
                if (LayerNamePattern.IsPattern(name))
                {
                    try { _ = LayerNamePattern.Create(name); }
                    catch (ArgumentException) { throw new JsonException($"Invalid layer pattern: {name}."); }
                }
            }
        }

        var bindings = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (category, family) in profile.FamilyBindings)
        {
            if (!categories.Contains(category) || !bindings.Add(category) || string.IsNullOrWhiteSpace(family))
                throw new JsonException($"Invalid or duplicate family binding: {category}.");
        }

        if (profile.RegionalStyle is { } style)
        {
            if (string.IsNullOrWhiteSpace(style.RegionCode) || string.IsNullOrWhiteSpace(style.RegionName)
                || string.IsNullOrWhiteSpace(style.BuildingTypology))
            {
                throw new JsonException("Profile regional style requires regionCode, regionName, and buildingTypology.");
            }
        }

        if (profile.ComplianceAdvisories is { } advisories)
        {
            ValidateComplianceAdvisories(advisories);
        }

        if (profile.WallThicknessCatalog is { } catalog)
        {
            foreach (var entry in catalog)
            {
                if (entry is null || !double.IsFinite(entry.MinMm) || !double.IsFinite(entry.MaxMm)
                    || entry.MinMm <= 0 || entry.MaxMm < entry.MinMm
                    || string.IsNullOrWhiteSpace(entry.RevitWallType))
                {
                    throw new JsonException("Invalid wall thickness catalog entry.");
                }
            }
        }
    }

    private static void ValidateComplianceAdvisories(ComplianceAdvisoryRules advisories)
    {
        if (string.IsNullOrWhiteSpace(advisories.CodeReference))
        {
            throw new JsonException("Compliance advisories require a codeReference.");
        }

        foreach (var property in typeof(ComplianceAdvisoryRules).GetProperties())
        {
            if (property.PropertyType != typeof(double)) continue;
            var value = (double)property.GetValue(advisories)!;
            if (!double.IsFinite(value) || value < 0)
            {
                throw new JsonException($"Invalid compliance advisory threshold: {property.Name}.");
            }
        }

        if (advisories.MaxSouthWestWwrPercent > 100 || advisories.MaxGroundCoveragePercent > 100)
        {
            throw new JsonException("Percentage compliance thresholds must not exceed 100.");
        }

        if (advisories.MinParapetHeightMm > advisories.MaxParapetHeightMm)
        {
            throw new JsonException("Minimum parapet height must not exceed maximum parapet height.");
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
