using Reviteer.Contracts;

namespace Reviteer.RevitBridge.Features.ModelBuilder;

public sealed record LevelConstraintPlan(string BaseLevelId, string TopLevelId, double BaseOffsetMm, double TopOffsetMm);

public sealed record SafeWallConstraintPlan(
    string BaseLevelId,
    string? TopLevelId,
    double BaseOffsetFeet,
    double TopOffsetFeet,
    double UnconnectedHeightFeet,
    bool UseTopConstraint,
    string? Warning);

public sealed record SafeColumnConstraintPlan(
    string BaseLevelId,
    string? TopLevelId,
    double BaseOffsetFeet,
    double TopOffsetFeet,
    double EffectiveHeightFeet,
    bool HasTopConstraint,
    string? Warning);

public static class LevelConstraintPlanner
{
    public const double DefaultFallbackHeightMm = 3000.0;

    public static LevelConstraintPlan Create(IReadOnlyDictionary<string, BuildingLevel> levels, string baseLevelId, string? topLevelId, double heightMm)
    {
        ArgumentNullException.ThrowIfNull(levels);
        if (!levels.TryGetValue(baseLevelId, out var baseLevel)) throw new ArgumentException($"Unknown base level '{baseLevelId}'.");
        topLevelId ??= baseLevelId;
        if (!levels.TryGetValue(topLevelId, out var topLevel)) throw new ArgumentException($"Unknown top level '{topLevelId}'.");
        if (!double.IsFinite(baseLevel.ElevationMm) || !double.IsFinite(topLevel.ElevationMm) || !double.IsFinite(heightMm) || heightMm <= 0 ||
            (topLevelId != baseLevelId && topLevel.ElevationMm <= baseLevel.ElevationMm))
            throw new ArgumentException("Level elevations and element height must define a positive finite span.");
        var offset = baseLevel.ElevationMm + heightMm - topLevel.ElevationMm;
        if (!double.IsFinite(offset)) throw new ArgumentException("Level offset must be finite.");
        return new(baseLevelId, topLevelId, 0, offset);
    }

    public static SafeWallConstraintPlan PlanWallSafe(
        IReadOnlyDictionary<string, double> levelElevationsFeet,
        string baseLevelId,
        string? topLevelId,
        double heightMm,
        double minCurveLengthFeet = RevitGeometrySanitizer.MinCurveFloorFeet,
        string? elementId = null)
    {
        ArgumentNullException.ThrowIfNull(levelElevationsFeet);
        if (!levelElevationsFeet.TryGetValue(baseLevelId, out var baseElevFt) || !double.IsFinite(baseElevFt))
        {
            throw new ArgumentException($"Unknown or invalid base level '{baseLevelId}'.", nameof(baseLevelId));
        }

        var idLabel = string.IsNullOrWhiteSpace(elementId) ? "wall" : elementId;
        var warnings = new List<string>();
        var effectiveHeightFt = ResolvePositiveHeightFeet(heightMm, minCurveLengthFeet, "Wall", idLabel, warnings);

        if (string.IsNullOrWhiteSpace(topLevelId))
        {
            return new SafeWallConstraintPlan(
                baseLevelId,
                TopLevelId: null,
                BaseOffsetFeet: 0.0,
                TopOffsetFeet: 0.0,
                UnconnectedHeightFeet: effectiveHeightFt,
                UseTopConstraint: false,
                Warning: CombineWarnings(warnings));
        }

        if (!levelElevationsFeet.TryGetValue(topLevelId, out var topElevFt) || !double.IsFinite(topElevFt))
        {
            warnings.Add($"Wall {idLabel}: top level '{topLevelId}' unavailable; keeping unconnected height ({RevitGeometrySanitizer.FeetToMillimetres(effectiveHeightFt):0.##} mm).");
            return new SafeWallConstraintPlan(
                baseLevelId,
                TopLevelId: null,
                BaseOffsetFeet: 0.0,
                TopOffsetFeet: 0.0,
                UnconnectedHeightFeet: effectiveHeightFt,
                UseTopConstraint: false,
                Warning: CombineWarnings(warnings));
        }

        const double baseOffsetFt = 0.0;
        var topOffsetFt = (baseElevFt + baseOffsetFt + effectiveHeightFt) - topElevFt;

        if (!double.IsFinite(topOffsetFt)
            || topElevFt <= baseElevFt + minCurveLengthFeet
            || (topElevFt + topOffsetFt) <= (baseElevFt + baseOffsetFt + minCurveLengthFeet))
        {
            warnings.Add($"Wall {idLabel}: top constraint '{topLevelId}' is inverted or non-positive relative to base '{baseLevelId}'; keeping unconnected positive height.");
            return new SafeWallConstraintPlan(
                baseLevelId,
                TopLevelId: null,
                BaseOffsetFeet: 0.0,
                TopOffsetFeet: 0.0,
                UnconnectedHeightFeet: effectiveHeightFt,
                UseTopConstraint: false,
                Warning: CombineWarnings(warnings));
        }

        return new SafeWallConstraintPlan(
            baseLevelId,
            TopLevelId: topLevelId,
            BaseOffsetFeet: baseOffsetFt,
            TopOffsetFeet: topOffsetFt,
            UnconnectedHeightFeet: effectiveHeightFt,
            UseTopConstraint: true,
            Warning: CombineWarnings(warnings));
    }

    public static SafeColumnConstraintPlan PlanColumnSafe(
        IReadOnlyDictionary<string, double> levelElevationsFeet,
        string baseLevelId,
        string? topLevelId,
        double heightMm,
        double minCurveLengthFeet = RevitGeometrySanitizer.MinCurveFloorFeet,
        string? elementId = null)
    {
        ArgumentNullException.ThrowIfNull(levelElevationsFeet);
        if (!levelElevationsFeet.TryGetValue(baseLevelId, out var baseElevFt) || !double.IsFinite(baseElevFt))
        {
            throw new ArgumentException($"Unknown or invalid base level '{baseLevelId}'.", nameof(baseLevelId));
        }

        var idLabel = string.IsNullOrWhiteSpace(elementId) ? "column" : elementId;
        var warnings = new List<string>();
        var effectiveHeightFt = ResolvePositiveHeightFeet(heightMm, minCurveLengthFeet, "Column", idLabel, warnings);
        const double baseOffsetFt = 0.0;

        string? resolvedTopId = null;
        double resolvedTopElevFt = 0.0;

        if (!string.IsNullOrWhiteSpace(topLevelId)
            && levelElevationsFeet.TryGetValue(topLevelId, out var candidateElevFt)
            && double.IsFinite(candidateElevFt)
            && candidateElevFt > baseElevFt + minCurveLengthFeet)
        {
            resolvedTopId = topLevelId;
            resolvedTopElevFt = candidateElevFt;
        }
        else
        {
            var nextHigher = levelElevationsFeet
                .Where(kv => double.IsFinite(kv.Value) && kv.Value > baseElevFt + minCurveLengthFeet)
                .OrderBy(kv => kv.Value)
                .ThenBy(kv => kv.Key, StringComparer.Ordinal)
                .FirstOrDefault();

            if (nextHigher.Key is not null)
            {
                resolvedTopId = nextHigher.Key;
                resolvedTopElevFt = nextHigher.Value;
                if (!string.IsNullOrWhiteSpace(topLevelId))
                {
                    warnings.Add($"Column {idLabel}: top level '{topLevelId}' is not strictly above base '{baseLevelId}'; clamped to '{resolvedTopId}'.");
                }
            }
            else if (!string.IsNullOrWhiteSpace(topLevelId))
            {
                warnings.Add($"Column {idLabel}: top level '{topLevelId}' is not strictly above base '{baseLevelId}' and no higher level exists; omitting top level binding.");
            }
        }

        if (resolvedTopId is null)
        {
            return new SafeColumnConstraintPlan(
                baseLevelId,
                TopLevelId: null,
                BaseOffsetFeet: baseOffsetFt,
                TopOffsetFeet: effectiveHeightFt,
                EffectiveHeightFeet: effectiveHeightFt,
                HasTopConstraint: false,
                Warning: CombineWarnings(warnings));
        }

        var topOffsetFt = (baseElevFt + baseOffsetFt + effectiveHeightFt) - resolvedTopElevFt;
        if (!double.IsFinite(topOffsetFt) || (resolvedTopElevFt + topOffsetFt) <= (baseElevFt + baseOffsetFt + minCurveLengthFeet))
        {
            topOffsetFt = (baseElevFt + baseOffsetFt + effectiveHeightFt) - resolvedTopElevFt;
            warnings.Add($"Column {idLabel}: clamped top offset to preserve positive height.");
        }

        return new SafeColumnConstraintPlan(
            baseLevelId,
            TopLevelId: resolvedTopId,
            BaseOffsetFeet: baseOffsetFt,
            TopOffsetFeet: topOffsetFt,
            EffectiveHeightFeet: effectiveHeightFt,
            HasTopConstraint: true,
            Warning: CombineWarnings(warnings));
    }

    private static double ResolvePositiveHeightFeet(
        double heightMm,
        double minCurveLengthFeet,
        string kindLabel,
        string idLabel,
        List<string> warnings)
    {
        var fallbackFeet = RevitGeometrySanitizer.MillimetresToFeet(DefaultFallbackHeightMm);
        if (!double.IsFinite(heightMm))
        {
            warnings.Add($"{kindLabel} {idLabel}: non-finite height ({heightMm} mm); using {DefaultFallbackHeightMm:0} mm.");
            return fallbackFeet;
        }

        var heightFeet = RevitGeometrySanitizer.MillimetresToFeet(heightMm);
        if (heightFeet <= minCurveLengthFeet)
        {
            warnings.Add($"{kindLabel} {idLabel}: non-positive or sub-tolerance height ({heightMm:0.##} mm); using {DefaultFallbackHeightMm:0} mm.");
            return fallbackFeet;
        }

        return heightFeet;
    }

    private static string? CombineWarnings(List<string> warnings)
        => warnings.Count > 0 ? string.Join(" ", warnings) : null;
}
