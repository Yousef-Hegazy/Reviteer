namespace Reviteer.RevitBridge.Features.ModelBuilder;

public enum TypeResolutionKind
{
    ExactMatch,
    PrefixStrippedMatch,
    ThicknessOrDimensionMatch,
    DuplicateRequested,
    FallbackFirstAvailable,
    SkippedNoCategory
}

public enum RevitElementCategoryKind
{
    Wall,
    Floor,
    Door,
    Window,
    Column
}

public sealed record WallTypeSnapshot(
    long ElementId,
    string FamilyName,
    string Name,
    double WidthFeet,
    bool IsBasic = true);

public sealed record FloorTypeSnapshot(
    long ElementId,
    string FamilyName,
    string Name,
    double? ThicknessFeet,
    bool IsFoundationSlab = false);

public sealed record FamilySymbolSnapshot(
    long ElementId,
    string FamilyName,
    string Name,
    double? WidthFeet,
    double? SecondaryDimensionFeet,
    bool IsPrimaryCategory = true,
    bool IsHosted = true);

public sealed record WallTypeResolution(
    TypeResolutionKind Kind,
    WallTypeSnapshot? MatchedType,
    WallTypeSnapshot? SourceTypeForDuplication,
    string? DuplicatedTypeName,
    double TargetWidthFeet,
    string? Warning);

public sealed record FloorTypeResolution(
    TypeResolutionKind Kind,
    FloorTypeSnapshot? MatchedType,
    string? Warning);

public sealed record FamilySymbolResolution(
    TypeResolutionKind Kind,
    FamilySymbolSnapshot? MatchedSymbol,
    string? Warning);

/// <summary>
/// Pure, headless-testable resilient type and family resolution helpers for Revit model building.
/// </summary>
public static class ElementTypeResolver
{
    public const double DefaultThicknessToleranceFeet = 0.001;
    public const double MinWallWidthMm = 10.0;
    public const double MinWallWidthFeet = MinWallWidthMm / 304.8;

    public static double MillimetresToFeet(double millimetres) => millimetres / 304.8;

    /// <summary>
    /// Strips a leading Revit family prefix such as <c>"Basic Wall:"</c> or <c>"Floor:"</c>.
    /// Returns <see langword="null"/> when no non-empty stripped suffix exists.
    /// </summary>
    public static string? StripTypePrefix(string? requestedName)
    {
        var trimmed = requestedName?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            return null;
        }

        var colonIndex = trimmed.IndexOf(':');
        if (colonIndex <= 0 || colonIndex >= trimmed.Length - 1)
        {
            return null;
        }

        var stripped = trimmed[(colonIndex + 1)..].Trim();
        return stripped.Length > 0 && !string.Equals(stripped, trimmed, StringComparison.OrdinalIgnoreCase)
            ? stripped
            : null;
    }

    public static WallTypeResolution ResolveWallType(
        string? requestedTypeName,
        string? sourceTypeName,
        double requestedThicknessMm,
        IReadOnlyList<WallTypeSnapshot> availableWallTypes,
        ISet<string> usedWallTypeNames,
        string? elementId = null,
        double widthToleranceFeet = DefaultThicknessToleranceFeet)
    {
        ArgumentNullException.ThrowIfNull(availableWallTypes);
        ArgumentNullException.ThrowIfNull(usedWallTypeNames);

        var effectiveThicknessMm = double.IsFinite(requestedThicknessMm)
            ? Math.Max(requestedThicknessMm, MinWallWidthMm)
            : 200.0;
        var targetWidthFeet = MillimetresToFeet(effectiveThicknessMm);
        var idLabel = string.IsNullOrWhiteSpace(elementId) ? "wall" : elementId;

        if (availableWallTypes.Count == 0)
        {
            return new(TypeResolutionKind.SkippedNoCategory, null, null, null, targetWidthFeet,
                $"[Walls] Skipped {idLabel}: No wall types loaded in active Revit template.");
        }

        var basicTypes = availableWallTypes
            .Where(t => t.IsBasic)
            .OrderBy(t => t.FamilyName, StringComparer.Ordinal)
            .ThenBy(t => t.Name, StringComparer.Ordinal)
            .ThenBy(t => t.ElementId)
            .ToArray();

        var candidates = basicTypes.Length > 0
            ? basicTypes
            : availableWallTypes.OrderBy(t => t.FamilyName, StringComparer.Ordinal).ThenBy(t => t.Name, StringComparer.Ordinal).ThenBy(t => t.ElementId).ToArray();

        if (!string.IsNullOrWhiteSpace(sourceTypeName) && !string.IsNullOrWhiteSpace(requestedTypeName))
        {
            return ResolveExplicitDuplicatedWallType(requestedTypeName, sourceTypeName, targetWidthFeet, candidates, usedWallTypeNames, idLabel);
        }

        var trimmedRequest = requestedTypeName?.Trim();
        if (!string.IsNullOrEmpty(trimmedRequest))
        {
            var namedMatch = MatchByName(trimmedRequest, candidates, t => t.FamilyName, t => t.Name);
            if (namedMatch.Matched is not null)
            {
                return new(namedMatch.Kind, namedMatch.Matched, null, null, targetWidthFeet, null);
            }
        }

        var closest = candidates
            .OrderBy(t => Math.Abs(t.WidthFeet - targetWidthFeet))
            .ThenBy(t => t.FamilyName, StringComparer.Ordinal)
            .ThenBy(t => t.Name, StringComparer.Ordinal)
            .First();

        if (Math.Abs(closest.WidthFeet - targetWidthFeet) <= widthToleranceFeet)
        {
            var warning = !string.IsNullOrEmpty(trimmedRequest)
                ? $"Wall type '{trimmedRequest}' not found; using '{closest.Name}'."
                : null;
            return new(TypeResolutionKind.ThicknessOrDimensionMatch, closest, null, null, targetWidthFeet, warning);
        }

        if (basicTypes.Length == 0)
        {
            var nonBasicWarning = !string.IsNullOrEmpty(trimmedRequest)
                ? $"Wall type '{trimmedRequest}' not found; using '{closest.Name}'."
                : $"Wall {idLabel}: using fallback type '{closest.Name}'; thickness may differ.";
            return new(TypeResolutionKind.FallbackFirstAvailable, closest, null, null, targetWidthFeet, nonBasicWarning);
        }

        var desiredName = !string.IsNullOrEmpty(trimmedRequest)
            ? StripTypePrefix(trimmedRequest) ?? trimmedRequest
            : $"Reviteer_Wall_{Math.Round(effectiveThicknessMm)}mm";
        var duplicatedName = ElementNameResolver.ResolveUniqueName(desiredName, usedWallTypeNames, fallbackPrefix: "WallType");

        var dupWarning = !string.IsNullOrEmpty(trimmedRequest)
            ? $"Wall type '{trimmedRequest}' not found; created '{duplicatedName}' ({effectiveThicknessMm:0.##}mm) from '{closest.Name}'."
            : $"No wall type with {effectiveThicknessMm:0.##}mm thickness found; created '{duplicatedName}' from '{closest.Name}'.";

        return new(TypeResolutionKind.DuplicateRequested, null, closest, duplicatedName, targetWidthFeet, dupWarning);
    }

    public static FloorTypeResolution ResolveFloorType(
        string? requestedFamilyName,
        double requestedThicknessMm,
        IReadOnlyList<FloorTypeSnapshot> availableFloorTypes,
        string? elementId = null,
        double thicknessToleranceFeet = DefaultThicknessToleranceFeet) =>
        ResolveSlabOrRoofType(
            requestedFamilyName,
            requestedThicknessMm,
            availableFloorTypes,
            elementId,
            "Floors",
            "floor",
            thicknessToleranceFeet);

    public static FloorTypeResolution ResolveRoofType(
        string? requestedFamilyName,
        double requestedThicknessMm,
        IReadOnlyList<FloorTypeSnapshot> availableRoofTypes,
        string? elementId = null,
        double thicknessToleranceFeet = DefaultThicknessToleranceFeet) =>
        ResolveSlabOrRoofType(
            requestedFamilyName,
            requestedThicknessMm,
            availableRoofTypes,
            elementId,
            "Roofs",
            "roof",
            thicknessToleranceFeet);

    private static FloorTypeResolution ResolveSlabOrRoofType(
        string? requestedFamilyName,
        double requestedThicknessMm,
        IReadOnlyList<FloorTypeSnapshot> availableTypes,
        string? elementId,
        string passTag,
        string noun,
        double thicknessToleranceFeet)
    {
        ArgumentNullException.ThrowIfNull(availableTypes);

        var idLabel = string.IsNullOrWhiteSpace(elementId) ? noun : elementId;
        if (availableTypes.Count == 0)
        {
            return new(TypeResolutionKind.SkippedNoCategory, null,
                $"[{passTag}] Skipped {idLabel}: No {noun} types loaded in active Revit template.");
        }

        var ordered = availableTypes
            .OrderBy(t => t.IsFoundationSlab)
            .ThenBy(t => t.FamilyName, StringComparer.Ordinal)
            .ThenBy(t => t.Name, StringComparer.Ordinal)
            .ThenBy(t => t.ElementId)
            .ToArray();

        var trimmedRequest = requestedFamilyName?.Trim();
        if (!string.IsNullOrEmpty(trimmedRequest))
        {
            var namedMatch = MatchByName(trimmedRequest, ordered, t => t.FamilyName, t => t.Name);
            if (namedMatch.Matched is not null)
            {
                return new(namedMatch.Kind, namedMatch.Matched, null);
            }
        }

        var nonFoundation = ordered.Where(t => !t.IsFoundationSlab).ToArray();
        var fallbackPool = nonFoundation.Length > 0 ? nonFoundation : ordered;

        var targetThicknessFeet = MillimetresToFeet(requestedThicknessMm);
        var withThickness = fallbackPool.Where(t => t.ThicknessFeet.HasValue).ToArray();
        if (withThickness.Length > 0)
        {
            var closest = withThickness
                .OrderBy(t => Math.Abs(t.ThicknessFeet!.Value - targetThicknessFeet))
                .ThenBy(t => t.FamilyName, StringComparer.Ordinal)
                .ThenBy(t => t.Name, StringComparer.Ordinal)
                .First();

            var title = char.ToUpperInvariant(noun[0]) + noun[1..];
            var warning = !string.IsNullOrEmpty(trimmedRequest)
                ? $"{title} type '{trimmedRequest}' not found; using '{closest.Name}'."
                : Math.Abs(closest.ThicknessFeet!.Value - targetThicknessFeet) <= thicknessToleranceFeet
                    ? null
                    : $"{title} {idLabel}: using fallback type '{closest.Name}'; thickness may differ.";

            return new(TypeResolutionKind.ThicknessOrDimensionMatch, closest, warning);
        }

        var firstAvailable = fallbackPool[0];
        var titleFallback = char.ToUpperInvariant(noun[0]) + noun[1..];
        var fallbackWarning = !string.IsNullOrEmpty(trimmedRequest)
            ? $"{titleFallback} type '{trimmedRequest}' not found; using '{firstAvailable.Name}'."
            : $"{titleFallback} {idLabel}: using fallback type '{firstAvailable.Name}'; thickness may differ.";

        return new(TypeResolutionKind.FallbackFirstAvailable, firstAvailable, fallbackWarning);
    }

    public static FamilySymbolResolution ResolveFamilySymbol(
        RevitElementCategoryKind categoryKind,
        string? requestedFamilyName,
        double requestedWidthMm,
        double requestedSecondaryMm,
        IReadOnlyList<FamilySymbolSnapshot> availableSymbols,
        string? elementId = null,
        double dimensionToleranceFeet = DefaultThicknessToleranceFeet)
    {
        ArgumentNullException.ThrowIfNull(availableSymbols);

        var (passTag, categoryLabel, categoryNoun) = categoryKind switch
        {
            RevitElementCategoryKind.Door => ("Doors", "Door", "door"),
            RevitElementCategoryKind.Window => ("Windows", "Window", "window"),
            RevitElementCategoryKind.Column => ("Columns", "Column", "column"),
            _ => throw new ArgumentOutOfRangeException(nameof(categoryKind), categoryKind, "Unsupported symbol category.")
        };

        var idLabel = string.IsNullOrWhiteSpace(elementId) ? categoryNoun : elementId;
        if (availableSymbols.Count == 0)
        {
            return new FamilySymbolResolution(
                TypeResolutionKind.SkippedNoCategory,
                MatchedSymbol: null,
                Warning: $"[{passTag}] Skipped {idLabel}: No {categoryNoun} families loaded in active Revit template.");
        }

        var pool = availableSymbols;
        if (categoryKind is RevitElementCategoryKind.Door or RevitElementCategoryKind.Window)
        {
            var hostedSymbols = availableSymbols.Where(s => s.IsHosted).ToArray();
            if (hostedSymbols.Length == 0)
            {
                return new FamilySymbolResolution(
                    TypeResolutionKind.SkippedNoCategory,
                    MatchedSymbol: null,
                    Warning: $"[{passTag}] Skipped {idLabel}: No wall-hosted (OneLevelBasedHosted) {categoryNoun} families loaded in active Revit template.");
            }

            pool = hostedSymbols;
        }

        var ordered = pool
            .OrderByDescending(s => s.IsPrimaryCategory)
            .ThenBy(s => s.FamilyName, StringComparer.Ordinal)
            .ThenBy(s => s.Name, StringComparer.Ordinal)
            .ThenBy(s => s.ElementId)
            .ToArray();

        var trimmedRequest = requestedFamilyName?.Trim();
        if (!string.IsNullOrEmpty(trimmedRequest))
        {
            var namedMatch = MatchByName(
                trimmedRequest,
                ordered,
                s => s.FamilyName,
                s => s.Name);
            if (namedMatch.Matched is not null)
            {
                return new FamilySymbolResolution(namedMatch.Kind, namedMatch.Matched, Warning: null);
            }
        }

        var targetWidthFeet = MillimetresToFeet(requestedWidthMm);
        var targetSecondaryFeet = MillimetresToFeet(requestedSecondaryMm);
        var withDimensions = ordered.Where(s => s.WidthFeet.HasValue || s.SecondaryDimensionFeet.HasValue).ToArray();

        if (withDimensions.Length > 0)
        {
            var closest = withDimensions
                .OrderBy(s => ScoreDimensionDistance(s, targetWidthFeet, targetSecondaryFeet))
                .ThenByDescending(s => s.IsPrimaryCategory)
                .ThenBy(s => s.FamilyName, StringComparer.Ordinal)
                .ThenBy(s => s.Name, StringComparer.Ordinal)
                .First();

            var widthMatches = closest.WidthFeet is { } w && Math.Abs(w - targetWidthFeet) <= dimensionToleranceFeet;
            var secondaryMatches = closest.SecondaryDimensionFeet is not { } sec || Math.Abs(sec - targetSecondaryFeet) <= dimensionToleranceFeet;
            var exactDimensionMatch = widthMatches && secondaryMatches;

            string? warning;
            if (!string.IsNullOrEmpty(trimmedRequest))
            {
                warning = $"{categoryLabel} family '{trimmedRequest}' not found; using '{closest.FamilyName}: {closest.Name}'.";
            }
            else if (exactDimensionMatch)
            {
                warning = null;
            }
            else
            {
                warning = $"{categoryLabel} {idLabel}: using fallback family '{closest.FamilyName}: {closest.Name}'; dimensions may differ.";
            }

            return new FamilySymbolResolution(TypeResolutionKind.ThicknessOrDimensionMatch, closest, warning);
        }

        var firstAvailable = ordered[0];
        var fallbackWarning = !string.IsNullOrEmpty(trimmedRequest)
            ? $"{categoryLabel} family '{trimmedRequest}' not found; using '{firstAvailable.FamilyName}: {firstAvailable.Name}'."
            : $"{categoryLabel} {idLabel}: using fallback family '{firstAvailable.FamilyName}: {firstAvailable.Name}'; dimensions may differ.";

        return new FamilySymbolResolution(TypeResolutionKind.FallbackFirstAvailable, firstAvailable, fallbackWarning);
    }

    private static WallTypeResolution ResolveExplicitDuplicatedWallType(
        string requestedTypeName,
        string sourceTypeName,
        double targetWidthFeet,
        WallTypeSnapshot[] candidates,
        ISet<string> usedWallTypeNames,
        string idLabel)
    {
        var existingTarget = MatchByName(requestedTypeName.Trim(), candidates, t => t.FamilyName, t => t.Name);
        if (existingTarget.Matched is not null)
        {
            return new WallTypeResolution(
                existingTarget.Kind,
                existingTarget.Matched,
                SourceTypeForDuplication: null,
                DuplicatedTypeName: null,
                TargetWidthFeet: targetWidthFeet,
                Warning: null);
        }

        var sourceMatch = MatchByName(sourceTypeName.Trim(), candidates, t => t.FamilyName, t => t.Name);
        var sourceType = sourceMatch.Matched ?? candidates
            .OrderBy(t => Math.Abs(t.WidthFeet - targetWidthFeet))
            .ThenBy(t => t.FamilyName, StringComparer.Ordinal)
            .ThenBy(t => t.Name, StringComparer.Ordinal)
            .First();

        var desiredName = StripTypePrefix(requestedTypeName) ?? requestedTypeName.Trim();
        var resolvedName = ElementNameResolver.ResolveUniqueName(desiredName, usedWallTypeNames, fallbackPrefix: "WallType");

        var warnings = new List<string>();
        if (sourceMatch.Matched is null)
        {
            warnings.Add($"Wall {idLabel}: source wall type '{sourceTypeName.Trim()}' not found; duplicating from '{sourceType.Name}'.");
        }
        if (!string.Equals(resolvedName, desiredName, StringComparison.Ordinal))
        {
            warnings.Add($"Wall {idLabel}: wall type '{desiredName}' already exists; created '{resolvedName}'.");
        }

        return new WallTypeResolution(
            TypeResolutionKind.DuplicateRequested,
            MatchedType: null,
            SourceTypeForDuplication: sourceType,
            DuplicatedTypeName: resolvedName,
            TargetWidthFeet: targetWidthFeet,
            Warning: warnings.Count > 0 ? string.Join(" ", warnings) : null);
    }

    private static (TypeResolutionKind Kind, T? Matched) MatchByName<T>(
        string trimmedRequest,
        IReadOnlyList<T> candidates,
        Func<T, string> familySelector,
        Func<T, string> nameSelector) where T : class
    {
        var exact = candidates.FirstOrDefault(c =>
        {
            var name = nameSelector(c).Trim();
            var family = familySelector(c).Trim();
            return string.Equals(name, trimmedRequest, StringComparison.OrdinalIgnoreCase)
                   || string.Equals($"{family}: {name}", trimmedRequest, StringComparison.OrdinalIgnoreCase);
        });
        if (exact is not null)
        {
            return (TypeResolutionKind.ExactMatch, exact);
        }

        var stripped = StripTypePrefix(trimmedRequest);
        if (stripped is not null)
        {
            var byStripped = candidates.FirstOrDefault(c =>
                string.Equals(nameSelector(c).Trim(), stripped, StringComparison.OrdinalIgnoreCase));
            if (byStripped is not null)
            {
                return (TypeResolutionKind.PrefixStrippedMatch, byStripped);
            }
        }

        return (TypeResolutionKind.FallbackFirstAvailable, null);
    }

    private static double ScoreDimensionDistance(
        FamilySymbolSnapshot symbol,
        double targetWidthFeet,
        double targetSecondaryFeet)
    {
        var widthDiff = symbol.WidthFeet.HasValue ? Math.Abs(symbol.WidthFeet.Value - targetWidthFeet) : 1000.0;
        var secondaryDiff = symbol.SecondaryDimensionFeet.HasValue ? Math.Abs(symbol.SecondaryDimensionFeet.Value - targetSecondaryFeet) : 0.0;
        return widthDiff + secondaryDiff;
    }
}
