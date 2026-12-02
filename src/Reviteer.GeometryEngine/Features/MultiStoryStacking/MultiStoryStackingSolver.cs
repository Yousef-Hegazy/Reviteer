using Reviteer.Contracts;

namespace Reviteer.GeometryEngine.Features.MultiStoryStacking;

public sealed class MultiStoryStackingSolver
{
    public Task<MultiStoryStackingResult> StackAsync(
        IReadOnlyList<FloorStackInput> floors,
        MultiStoryStackingOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(floors);
        options ??= new MultiStoryStackingOptions();
        ValidateOptions(options);

        return Task.Run(() => Stack(floors, options, cancellationToken), cancellationToken);
    }

    private static MultiStoryStackingResult Stack(
        IReadOnlyList<FloorStackInput> floors,
        MultiStoryStackingOptions options,
        CancellationToken token)
    {
        var resolved = LevelStackResolver.Resolve(floors, options.Defaults, token);
        var (alignedFloors, unifiedGrids, warnings) = FloorAlignmentSolver.Align(resolved, options, token);
        var (allSlabs, allShafts) = ShaftSolver.Solve(alignedFloors, options, token);
        var (finalLevels, allRoofs, parapetWalls, parapetSummaries) =
            RoofAndNajdiParapetSolver.Solve(alignedFloors, allSlabs, options, token);

        var levelRank = finalLevels
            .OrderBy(l => l.ElevationMm)
            .ThenBy(l => l.Id, StringComparer.Ordinal)
            .Select((l, idx) => (l.Id, idx))
            .ToDictionary(x => x.Id, x => x.idx, StringComparer.Ordinal);

        // Remap wall IDs deterministically while preserving opening -> wall host links per level.
        var wallIdMap = new Dictionary<(string LevelId, string OldWallId), string>();
        var orderedWalls = alignedFloors
            .SelectMany(f => f.Walls)
            .Concat(parapetWalls)
            .Select(NormalizeWallEndpoints)
            .OrderBy(w => levelRank[w.LevelId])
            .ThenBy(w => w.LevelId, StringComparer.Ordinal)
            .ThenBy(w => w.Role)
            .ThenBy(w => w.Start.X)
            .ThenBy(w => w.Start.Y)
            .ThenBy(w => w.End.X)
            .ThenBy(w => w.End.Y)
            .ThenBy(w => w.ThicknessMm)
            .ThenBy(w => w.HeightMm)
            .ToArray();

        var walls = new WallElement[orderedWalls.Length];
        for (var i = 0; i < orderedWalls.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var w = orderedWalls[i];
            var newId = $"wall-{i + 1:D6}";
            if (!string.IsNullOrEmpty(w.Id))
                wallIdMap[(w.LevelId, w.Id)] = newId;
            walls[i] = w with { Id = newId };
        }

        var openings = alignedFloors
            .SelectMany(f => f.Openings.Select(o => o with { WallId = wallIdMap[(f.Resolved.Level.Id, o.WallId)] }))
            .OrderBy(o => o.WallId, StringComparer.Ordinal)
            .ThenBy(o => o.Kind)
            .ThenBy(o => o.Position.X)
            .ThenBy(o => o.Position.Y)
            .ThenBy(o => o.WidthMm)
            .Select((o, i) => o with { Id = $"opening-{i + 1:D6}" })
            .ToArray();

        var slabs = allSlabs
            .OrderBy(s => levelRank[s.LevelId])
            .ThenBy(s => s.LevelId, StringComparer.Ordinal)
            .ThenBy(s => s.Boundary[0].X)
            .ThenBy(s => s.Boundary[0].Y)
            .ThenBy(s => s.Boundary.Count)
            .Select((s, i) => s with
            {
                Id = $"slab-{i + 1:D6}",
                Boundary = Freeze(s.Boundary),
                InnerBoundaries = Freeze(s.InnerBoundaries.Select(Freeze).ToArray())
            })
            .ToArray();

        var rooms = alignedFloors
            .SelectMany(f => f.Rooms)
            .OrderBy(r => levelRank[r.LevelId])
            .ThenBy(r => r.LevelId, StringComparer.Ordinal)
            .ThenBy(r => r.Name, StringComparer.Ordinal)
            .ThenBy(r => r.Boundary.Count > 0 ? r.Boundary[0].X : 0)
            .ThenBy(r => r.Boundary.Count > 0 ? r.Boundary[0].Y : 0)
            .Select((r, i) => r with { Id = $"room-{i + 1:D6}", Boundary = Freeze(r.Boundary) })
            .ToArray();

        var columns = alignedFloors
            .SelectMany(f => f.Columns)
            .OrderBy(c => levelRank[c.LevelId])
            .ThenBy(c => c.LevelId, StringComparer.Ordinal)
            .ThenBy(c => c.Position.X)
            .ThenBy(c => c.Position.Y)
            .ThenBy(c => c.Shape)
            .Select((c, i) => c with { Id = $"column-{i + 1:D6}" })
            .ToArray();

        var beams = alignedFloors
            .SelectMany(f => f.Beams)
            .OrderBy(b => levelRank[b.LevelId])
            .ThenBy(b => b.Start.X)
            .ThenBy(b => b.Start.Y)
            .Select((b, i) => b with { Id = $"beam-{i + 1:D6}" })
            .ToArray();

        var stairs = alignedFloors
            .SelectMany(f => f.Stairs)
            .OrderBy(s => levelRank[s.LevelId])
            .ThenBy(s => s.Boundary.Count > 0 ? s.Boundary[0].X : 0)
            .Select((s, i) => s with
            {
                Id = $"stair-{i + 1:D6}",
                Boundary = Freeze(s.Boundary),
                Runs = Freeze(s.Runs),
                Landings = Freeze(s.Landings.Select(l => l with { Boundary = Freeze(l.Boundary) }).ToArray()),
                SourceEntityIds = Freeze(s.SourceEntityIds),
                MissingInputs = Freeze(s.MissingInputs)
            })
            .ToArray();

        var ramps = alignedFloors
            .SelectMany(f => f.Ramps)
            .OrderBy(r => levelRank[r.LevelId])
            .ThenBy(r => r.Boundary.Count > 0 ? r.Boundary[0].X : 0)
            .Select((r, i) => r with { Id = $"ramp-{i + 1:D6}", Boundary = Freeze(r.Boundary) })
            .ToArray();

        var ceilings = alignedFloors
            .SelectMany(f => f.Ceilings)
            .OrderBy(c => levelRank[c.LevelId])
            .ThenBy(c => c.Boundary.Count > 0 ? c.Boundary[0].X : 0)
            .Select((c, i) => c with { Id = $"ceiling-{i + 1:D6}", Boundary = Freeze(c.Boundary) })
            .ToArray();

        var roofs = allRoofs
            .OrderBy(r => levelRank[r.LevelId])
            .ThenBy(r => r.LevelId, StringComparer.Ordinal)
            .ThenBy(r => r.Boundary[0].X)
            .ThenBy(r => r.Boundary[0].Y)
            .Select((r, i) => r with
            {
                Id = $"roof-{i + 1:D6}",
                Boundary = Freeze(r.Boundary),
                InnerBoundaries = Freeze(r.InnerBoundaries.Select(Freeze).ToArray())
            })
            .ToArray();

        var shafts = allShafts
            .OrderBy(s => levelRank[s.LevelId])
            .ThenBy(s => s.LevelId, StringComparer.Ordinal)
            .ThenBy(s => s.Boundary[0].X)
            .ThenBy(s => s.Boundary[0].Y)
            .Select((s, i) => s with { Id = $"shaft-{i + 1:D6}", Boundary = Freeze(s.Boundary) })
            .ToArray();

        var orderedLevels = finalLevels
            .OrderBy(l => l.ElevationMm)
            .ThenBy(l => l.Id, StringComparer.Ordinal)
            .ToArray();

        var model = new SemanticBuildingModel
        {
            ProjectInfo = options.ProjectInfo,
            Levels = Freeze(orderedLevels),
            Grids = Freeze(unifiedGrids),
            Walls = Freeze(walls),
            Openings = Freeze(openings),
            FloorSlabs = Freeze(slabs),
            Rooms = Freeze(rooms),
            Columns = Freeze(columns),
            Beams = Freeze(beams),
            Stairs = Freeze(stairs),
            Ramps = Freeze(ramps),
            Ceilings = Freeze(ceilings),
            Roofs = Freeze(roofs),
            ShaftOpenings = Freeze(shafts)
        };

        return new MultiStoryStackingResult(
            model,
            Freeze(alignedFloors.Select(f => f.Report).ToArray()),
            Freeze(parapetSummaries),
            Freeze(warnings));
    }

    private static WallElement NormalizeWallEndpoints(WallElement wall)
    {
        if (wall.Start.X > wall.End.X || (wall.Start.X == wall.End.X && wall.Start.Y > wall.End.Y))
            return wall with { Start = wall.End, End = wall.Start };
        return wall;
    }

    private static void ValidateOptions(MultiStoryStackingOptions options)
    {
        if (!double.IsFinite(options.GridAlignmentToleranceMm) || options.GridAlignmentToleranceMm < 0)
            throw new ArgumentOutOfRangeException(nameof(options));
        if (!double.IsFinite(options.ShaftOverlapThreshold) || options.ShaftOverlapThreshold <= 0 || options.ShaftOverlapThreshold > 1)
            throw new ArgumentOutOfRangeException(nameof(options));
        if (!double.IsFinite(options.MinShaftAreaMm2) || options.MinShaftAreaMm2 <= 0)
            throw new ArgumentOutOfRangeException(nameof(options));
    }

    private static System.Collections.ObjectModel.ReadOnlyCollection<T> Freeze<T>(IEnumerable<T> items)
        => Array.AsReadOnly(items.ToArray());
}
