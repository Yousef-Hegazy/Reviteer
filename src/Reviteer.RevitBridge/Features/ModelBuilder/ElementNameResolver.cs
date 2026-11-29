using Reviteer.Contracts;

namespace Reviteer.RevitBridge.Features.ModelBuilder;

public sealed record ExistingLevelSnapshot(long ElementId, string Name, double ElevationFeet);

public enum LevelResolutionKind
{
    ReuseByName,
    ReuseByElevation,
    CreateNew
}

public sealed record LevelResolution(
    LevelResolutionKind Kind,
    long? ExistingElementId,
    string ResolvedName,
    bool ShouldUpdateElevation,
    bool ShouldRename,
    string? Warning);

/// <summary>
/// Pure, headless-testable naming and collision-resolution helpers for Revit model building.
/// </summary>
public static class ElementNameResolver
{
    public const double DefaultElevationToleranceFeet = 0.001;

    /// <summary>
    /// Returns a guaranteed-unique name against <paramref name="existingNames"/> (case-insensitive),
    /// generating a deterministic suffix when blank or already taken, and reserves it when <paramref name="reserve"/> is true.
    /// </summary>
    public static string ResolveUniqueName(
        string? desiredName,
        ISet<string> existingNames,
        string fallbackPrefix = "Item",
        bool reserve = true)
    {
        ArgumentNullException.ThrowIfNull(existingNames);
        var trimmed = desiredName?.Trim() ?? string.Empty;

        if (string.IsNullOrWhiteSpace(trimmed))
        {
            var index = 1;
            while (true)
            {
                var candidate = $"{fallbackPrefix}{index}";
                if (!existingNames.Contains(candidate))
                {
                    if (reserve) existingNames.Add(candidate);
                    return candidate;
                }
                index++;
            }
        }

        if (!existingNames.Contains(trimmed))
        {
            if (reserve) existingNames.Add(trimmed);
            return trimmed;
        }

        var suffix = 2;
        while (true)
        {
            var candidate = $"{trimmed}-{suffix}";
            if (!existingNames.Contains(candidate))
            {
                if (reserve) existingNames.Add(candidate);
                return candidate;
            }
            suffix++;
        }
    }

    /// <summary>
    /// Resolves whether a requested building level should reuse an existing Revit level by name,
    /// reuse an unclaimed existing level at the same elevation, or create a new uniquely named level.
    /// </summary>
    public static LevelResolution ResolveLevel(
        string? desiredName,
        double targetElevationFeet,
        IReadOnlyList<ExistingLevelSnapshot> existingLevels,
        ISet<string> usedNames,
        ISet<long> claimedLevelIds,
        double elevationToleranceFeet = DefaultElevationToleranceFeet)
    {
        ArgumentNullException.ThrowIfNull(existingLevels);
        ArgumentNullException.ThrowIfNull(usedNames);
        ArgumentNullException.ThrowIfNull(claimedLevelIds);

        var trimmed = desiredName?.Trim() ?? string.Empty;

        if (trimmed.Length > 0)
        {
            var byName = existingLevels.FirstOrDefault(
                l => string.Equals(l.Name, trimmed, StringComparison.OrdinalIgnoreCase));
            if (byName is not null)
            {
                claimedLevelIds.Add(byName.ElementId);
                usedNames.Add(byName.Name);
                var shouldUpdateElevation = Math.Abs(byName.ElevationFeet - targetElevationFeet) > elevationToleranceFeet;
                return new LevelResolution(
                    LevelResolutionKind.ReuseByName,
                    byName.ElementId,
                    byName.Name,
                    shouldUpdateElevation,
                    ShouldRename: false,
                    Warning: null);
            }
        }

        var byElevation = existingLevels.FirstOrDefault(
            l => !claimedLevelIds.Contains(l.ElementId)
                 && Math.Abs(l.ElevationFeet - targetElevationFeet) <= elevationToleranceFeet);
        if (byElevation is not null)
        {
            claimedLevelIds.Add(byElevation.ElementId);
            var canRename = trimmed.Length > 0 && !usedNames.Contains(trimmed);
            if (canRename)
            {
                usedNames.Remove(byElevation.Name);
                usedNames.Add(trimmed);
                return new LevelResolution(
                    LevelResolutionKind.ReuseByElevation,
                    byElevation.ElementId,
                    trimmed,
                    ShouldUpdateElevation: false,
                    ShouldRename: true,
                    Warning: null);
            }

            usedNames.Add(byElevation.Name);
            return new LevelResolution(
                LevelResolutionKind.ReuseByElevation,
                byElevation.ElementId,
                byElevation.Name,
                ShouldUpdateElevation: false,
                ShouldRename: false,
                Warning: $"Level '{desiredName}' matches elevation of existing '{byElevation.Name}'; reusing '{byElevation.Name}'.");
        }

        var resolvedName = ResolveUniqueName(trimmed, usedNames, fallbackPrefix: "Level");
        var warning = string.Equals(resolvedName, trimmed, StringComparison.Ordinal)
            ? null
            : $"Level '{desiredName}' renamed to '{resolvedName}' to avoid duplicate or blank level name.";

        return new LevelResolution(
            LevelResolutionKind.CreateNew,
            null,
            resolvedName,
            ShouldUpdateElevation: false,
            ShouldRename: true,
            Warning: warning);
    }

    public static string DescribeElement(object item) => item switch
    {
        BuildingLevel x => $"level '{x.Name}' ({x.Id})",
        GridLine x => $"grid '{x.Name}' ({x.Id})",
        WallElement x => $"wall '{x.TypeName ?? x.Id}' ({x.Id})",
        FloorSlab x => $"floor '{x.FamilyName ?? x.Id}' ({x.Id})",
        ColumnElement x => $"column '{x.FamilyName ?? x.Id}' ({x.Id})",
        OpeningElement x => $"opening '{x.FamilyName ?? x.Id}' ({x.Id})",
        RoomElement x => $"room '{x.Name ?? x.Id}' ({x.Id})",
        _ => item.GetType().Name
    };

    public static string FormatPassError(ModelBuildPass pass, object item, Exception ex)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(ex);
        return $"[{pass}] Failed on {DescribeElement(item)}: {ex.Message}";
    }
}
