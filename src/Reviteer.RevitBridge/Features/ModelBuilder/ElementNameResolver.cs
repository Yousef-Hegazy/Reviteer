using System.Text;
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

    private static readonly char[] ForbiddenCharacters =
        ['\\', ':', '{', '}', '[', ']', '|', ';', '<', '>', '?', '`', '~'];

    /// <summary>
    /// Checks whether <paramref name="name"/> satisfies Revit's <c>NamingUtils.IsValidName</c> rules
    /// (non-empty, trimmed, no control characters, and none of <c>\ : { } [ ] | ; &lt; &gt; ? ` ~</c>).
    /// </summary>
    public static bool IsValidRevitName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        if (name.Length != name.Trim().Length)
        {
            return false;
        }

        foreach (var ch in name)
        {
            if (char.IsControl(ch) || Array.IndexOf(ForbiddenCharacters, ch) >= 0)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Strips/replaces all Revit-forbidden characters (<c>\ : { } [ ] | ; &lt; &gt; ? ` ~</c>),
    /// control characters, and newlines, trims whitespace, and returns <paramref name="fallbackPrefix"/>
    /// if provided and the sanitized name is empty.
    /// </summary>
    public static string SanitizeRevitName(string? rawName, string? fallbackPrefix = null)
    {
        var cleaned = CleanCharacters(rawName);
        if (cleaned.Length > 0)
        {
            return cleaned;
        }

        if (fallbackPrefix is null)
        {
            return string.Empty;
        }

        var cleanedFallback = CleanCharacters(fallbackPrefix);
        return cleanedFallback.Length > 0 ? cleanedFallback : "Item";
    }

    /// <summary>
    /// Returns a guaranteed-unique, Revit-safe name against <paramref name="existingNames"/> (case-insensitive),
    /// sanitizing forbidden characters first, generating a deterministic suffix when blank or already taken,
    /// and reserving it when <paramref name="reserve"/> is true.
    /// </summary>
    public static string ResolveUniqueName(
        string? desiredName,
        ISet<string> existingNames,
        string fallbackPrefix = "Item",
        bool reserve = true)
    {
        ArgumentNullException.ThrowIfNull(existingNames);

        var safePrefix = SanitizeRevitName(fallbackPrefix, "Item");
        var sanitized = SanitizeRevitName(desiredName);

        if (string.IsNullOrWhiteSpace(sanitized))
        {
            var index = 1;
            while (true)
            {
                var candidate = $"{safePrefix}{index}";
                if (!existingNames.Contains(candidate))
                {
                    if (reserve) existingNames.Add(candidate);
                    return candidate;
                }

                index++;
            }
        }

        if (!existingNames.Contains(sanitized))
        {
            if (reserve) existingNames.Add(sanitized);
            return sanitized;
        }

        var suffix = 2;
        while (true)
        {
            var candidate = $"{sanitized}-{suffix}";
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

        var sanitized = SanitizeRevitName(desiredName);

        if (sanitized.Length > 0)
        {
            var byName = existingLevels.FirstOrDefault(
                l => string.Equals(l.Name, sanitized, StringComparison.OrdinalIgnoreCase));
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
            var canRename = sanitized.Length > 0 && !usedNames.Contains(sanitized);
            if (canRename)
            {
                usedNames.Remove(byElevation.Name);
                usedNames.Add(sanitized);
                return new LevelResolution(
                    LevelResolutionKind.ReuseByElevation,
                    byElevation.ElementId,
                    sanitized,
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

        var resolvedName = ResolveUniqueName(sanitized, usedNames, fallbackPrefix: "Level");
        var warning = string.Equals(resolvedName, desiredName?.Trim(), StringComparison.Ordinal)
            ? null
            : $"Level '{desiredName}' renamed to '{resolvedName}' to ensure a valid unique level name.";

        return new LevelResolution(
            LevelResolutionKind.CreateNew,
            null,
            resolvedName,
            ShouldUpdateElevation: false,
            ShouldRename: true,
            Warning: warning);
    }

    public static string GetElementId(object item) => item switch
    {
        BuildingLevel x => x.Id,
        GridLine x => x.Id,
        WallElement x => x.Id,
        FloorSlab x => x.Id,
        RoofElement x => x.Id,
        ShaftOpeningElement x => x.Id,
        ColumnElement x => x.Id,
        OpeningElement x => x.Id,
        RoomElement x => x.Id,
        TextNoteElement x => x.Id,
        _ => item.GetType().Name
    };

    public static string DescribeElement(object item) => item switch
    {
        BuildingLevel x => $"level '{x.Name}' ({x.Id})",
        GridLine x => $"grid '{x.Name}' ({x.Id})",
        WallElement x => $"wall '{x.TypeName ?? x.Id}' ({x.Id})",
        FloorSlab x => $"floor '{x.FamilyName ?? x.Id}' ({x.Id})",
        RoofElement x => $"roof '{x.FamilyName ?? x.Id}' ({x.Id})",
        ShaftOpeningElement x => $"shaft '{x.Id}'",
        ColumnElement x => $"column '{x.FamilyName ?? x.Id}' ({x.Id})",
        OpeningElement x => $"opening '{x.FamilyName ?? x.Id}' ({x.Id})",
        RoomElement x => $"room '{x.Name ?? x.Id}' ({x.Id})",
        TextNoteElement x => $"text note '{x.Text}' ({x.Id})",
        _ => item.GetType().Name
    };

    public static string FormatPassError(ModelBuildPass pass, object item, Exception ex)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(ex);
        return $"[{pass}] Failed on {DescribeElement(item)}: {ex.Message}";
    }

    public static string FormatPassSkip(ModelBuildPass pass, object item, string reason)
    {
        ArgumentNullException.ThrowIfNull(item);
        return $"[{pass}] Skipped {GetElementId(item)}: {reason}";
    }

    private static string CleanCharacters(string? rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(rawName.Length);
        var pendingSpace = false;

        foreach (var ch in rawName)
        {
            var isForbidden = char.IsControl(ch)
                              || char.IsWhiteSpace(ch)
                              || Array.IndexOf(ForbiddenCharacters, ch) >= 0;
            if (isForbidden)
            {
                if (sb.Length > 0)
                {
                    pendingSpace = true;
                }

                continue;
            }

            if (pendingSpace)
            {
                sb.Append(' ');
                pendingSpace = false;
            }

            sb.Append(ch);
        }

        return sb.ToString().Trim();
    }
}
