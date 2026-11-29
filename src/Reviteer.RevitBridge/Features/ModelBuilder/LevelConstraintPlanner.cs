using Reviteer.Contracts;

namespace Reviteer.RevitBridge.Features.ModelBuilder;

public sealed record LevelConstraintPlan(string BaseLevelId, string TopLevelId, double BaseOffsetMm, double TopOffsetMm);

public static class LevelConstraintPlanner
{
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
}
