using Reviteer.Contracts;

namespace Reviteer.GeometryEngine.Features.MultiStoryStacking;

internal sealed record ResolvedFloor(FloorStackInput Input, BuildingLevel Level, FloorRole Role);

internal static class LevelStackResolver
{
    public static IReadOnlyList<ResolvedFloor> Resolve(
        IReadOnlyList<FloorStackInput> floors, FirmProfileDefaults defaults, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(floors);
        ArgumentNullException.ThrowIfNull(defaults);
        if (floors.Count == 0)
            throw new ArgumentException("At least one floor input is required.", nameof(floors));

        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var floor in floors)
        {
            token.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(floor);
            if (string.IsNullOrWhiteSpace(floor.LevelId) || string.IsNullOrWhiteSpace(floor.LevelName))
                throw new ArgumentException("Each floor must have a non-empty LevelId and LevelName.", nameof(floors));
            if (!seenIds.Add(floor.LevelId))
                throw new ArgumentException($"Duplicate LevelId '{floor.LevelId}'.", nameof(floors));
            if (floor.ElevationMm is not null && !double.IsFinite(floor.ElevationMm.Value))
                throw new ArgumentException($"Floor '{floor.LevelId}' has a non-finite elevation.", nameof(floors));
            if (!double.IsFinite(floor.RotationDeg))
                throw new ArgumentException($"Floor '{floor.LevelId}' has a non-finite rotation.", nameof(floors));
        }

        var roles = floors.Select(f => f.Role ?? InferRole(f)).ToArray();
        var elevations = ResolveElevations(floors, roles, defaults);
        var resolved = floors
            .Select((floor, i) => new ResolvedFloor(
                floor,
                new BuildingLevel(floor.LevelId, floor.LevelName, Round(elevations[i])),
                roles[i]))
            .OrderBy(r => r.Level.ElevationMm)
            .ThenBy(r => r.Level.Id, StringComparer.Ordinal)
            .ToArray();

        return resolved;
    }

    public static double ResolveFloorHeight(IReadOnlyList<ResolvedFloor> floors, int index, FirmProfileDefaults defaults)
    {
        if (index + 1 < floors.Count)
        {
            var delta = floors[index + 1].Level.ElevationMm - floors[index].Level.ElevationMm;
            if (delta > 0) return Round(delta);
        }

        return floors[index].Role == FloorRole.Ground
            ? defaults.FloorToFloorGroundMm
            : defaults.FloorToFloorTypicalMm;
    }

    internal static FloorRole InferRole(FloorStackInput floor)
    {
        var name = floor.LevelName;
        if (ContainsAny(name, "roof", "penthouse", "parapet", "سطح")) return FloorRole.Roof;
        if (ContainsAny(name, "annex", "ملحق")) return FloorRole.Annex;
        if (ContainsAny(name, "basement", "cellar", "قبو", "بدروم") || floor.ElevationMm is < 0) return FloorRole.Basement;
        if (ContainsAny(name, "ground", "gf", "أرضي", "ارضي") || floor.ElevationMm is >= 0 and < 1000) return FloorRole.Ground;
        return FloorRole.Typical;
    }

    private static double[] ResolveElevations(
        IReadOnlyList<FloorStackInput> floors, FloorRole[] roles, FirmProfileDefaults defaults)
    {
        // Order indices by stack role so missing elevations cascade cleanly regardless of input list order.
        var ordered = Enumerable.Range(0, floors.Count)
            .OrderBy(i => RoleRank(roles[i]))
            .ThenBy(i => floors[i].ElevationMm ?? double.MaxValue)
            .ThenBy(i => i)
            .ToArray();

        var result = new double[floors.Count];
        var groundPos = Array.FindIndex(ordered, i => roles[i] == FloorRole.Ground);
        if (groundPos < 0)
            groundPos = Array.FindIndex(ordered, i => roles[i] != FloorRole.Basement);
        if (groundPos < 0)
            groundPos = 0;

        var groundIdx = ordered[groundPos];
        var cursor = floors[groundIdx].ElevationMm ?? defaults.GroundFloorElevationAboveStreetMm;
        result[groundIdx] = cursor;

        for (var pos = groundPos - 1; pos >= 0; pos--)
        {
            var idx = ordered[pos];
            if (floors[idx].ElevationMm is { } explicitElev)
            {
                result[idx] = explicitElev;
                cursor = explicitElev;
            }
            else
            {
                cursor -= defaults.FloorToFloorTypicalMm;
                result[idx] = cursor;
            }
        }

        cursor = result[groundIdx];
        for (var pos = groundPos + 1; pos < ordered.Length; pos++)
        {
            var idx = ordered[pos];
            if (floors[idx].ElevationMm is { } explicitElev)
            {
                result[idx] = explicitElev;
                cursor = explicitElev;
            }
            else
            {
                var prevRole = roles[ordered[pos - 1]];
                var step = prevRole == FloorRole.Ground ? defaults.FloorToFloorGroundMm : defaults.FloorToFloorTypicalMm;
                cursor += step;
                result[idx] = cursor;
            }
        }

        return result;
    }

    private static int RoleRank(FloorRole role) => role switch
    {
        FloorRole.Basement => 0,
        FloorRole.Ground => 1,
        FloorRole.Typical => 2,
        FloorRole.Annex => 3,
        FloorRole.Roof => 4,
        _ => 2
    };

    private static bool ContainsAny(string source, params string[] terms)
        => terms.Any(t => source.Contains(t, StringComparison.OrdinalIgnoreCase));

    private static double Round(double value) => Math.Round(value, 6);
}
