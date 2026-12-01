using Reviteer.Contracts;
using Reviteer.RevitBridge.Features.AnnotationPrototype;
using Reviteer.RevitBridge.Features.ViewGeneration;

namespace Reviteer.RevitBridge.Features.DimensionAndTag;

public interface IDimensionAndTagPlanner
{
    DimensionAndTagPlan Plan(SemanticBuildingModel model, DocumentGenerationOptions? options = null);
}

/// <summary>
/// Orchestrates deterministic tiered exterior dimension chains and collision-checked
/// tag placement per level by delegating to <see cref="IChainedDimensionLineBuilder"/>
/// and <see cref="ICollisionCheckedTagPlacer"/>.
/// </summary>
public sealed class DimensionAndTagPlanner(
    IChainedDimensionLineBuilder dimensionBuilder,
    ICollisionCheckedTagPlacer tagPlacer) : IDimensionAndTagPlanner
{
    private readonly IChainedDimensionLineBuilder _dimensionBuilder = dimensionBuilder
        ?? throw new ArgumentNullException(nameof(dimensionBuilder));
    private readonly ICollisionCheckedTagPlacer _tagPlacer = tagPlacer
        ?? throw new ArgumentNullException(nameof(tagPlacer));

    public DimensionAndTagPlan Plan(SemanticBuildingModel model, DocumentGenerationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(model);

        var effectiveOptions = options ?? new DocumentGenerationOptions(true, true, true, true);
        if (!effectiveOptions.GenerateAnnotations)
        {
            return new DimensionAndTagPlan([], 0, 0, 0);
        }

        var bounds = ViewGenerationPlanner.ComputeModelBounds(model);
        var wallsById = model.Walls.ToDictionary(w => w.Id, w => w, StringComparer.Ordinal);
        var orderedLevels = model.Levels
            .OrderBy(l => l.ElevationMm)
            .ThenBy(l => l.Id, StringComparer.Ordinal)
            .ToArray();

        var levelPlans = new List<LevelAnnotationPlan>(orderedLevels.Length);
        var totalChains = 0;
        var totalTags = 0;
        var unresolvedOverlaps = 0;

        foreach (var level in orderedLevels)
        {
            var levelWalls = model.Walls
                .Where(w => string.Equals(w.LevelId, level.Id, StringComparison.Ordinal))
                .OrderBy(w => w.Id, StringComparer.Ordinal)
                .ToArray();

            var dimCandidates = new List<DimensionReferenceCandidate>();
            foreach (var grid in model.Grids.OrderBy(g => g.Id, StringComparer.Ordinal))
            {
                var mid = new Point2((grid.Start.X + grid.End.X) * 0.5, (grid.Start.Y + grid.End.Y) * 0.5);
                dimCandidates.Add(new DimensionReferenceCandidate($"grid:{grid.Id}", DimensionTargetKind.Grid, mid));
            }

            foreach (var wall in levelWalls)
            {
                var mid = new Point2((wall.Start.X + wall.End.X) * 0.5, (wall.Start.Y + wall.End.Y) * 0.5);
                dimCandidates.Add(new DimensionReferenceCandidate($"wall:{wall.Id}", DimensionTargetKind.WallCenterline, mid));
            }

            var chains = dimCandidates.Count >= 2
                ? _dimensionBuilder.BuildTieredExteriorChains(dimCandidates, bounds, level.ElevationMm)
                : [];

            var tagRequests = new List<TagPlacementRequest>();
            foreach (var room in model.Rooms
                .Where(r => string.Equals(r.LevelId, level.Id, StringComparison.Ordinal))
                .OrderBy(r => r.Id, StringComparer.Ordinal))
            {
                var anchor = ComputeCentroid(room.Boundary);
                tagRequests.Add(new TagPlacementRequest(
                    TargetId: room.Id,
                    Kind: TagTargetKind.Room,
                    AnchorPointMm: anchor,
                    EstimatedWidthMm: 1400,
                    EstimatedHeightMm: 600,
                    Priority: 1));
            }

            foreach (var opening in model.Openings.OrderBy(o => o.Id, StringComparer.Ordinal))
            {
                if (!wallsById.TryGetValue(opening.WallId, out var hostWall)
                    || !string.Equals(hostWall.LevelId, level.Id, StringComparison.Ordinal))
                {
                    continue;
                }

                var kind = opening.Kind == OpeningKind.Door ? TagTargetKind.Door : TagTargetKind.Window;
                tagRequests.Add(new TagPlacementRequest(
                    TargetId: opening.Id,
                    Kind: kind,
                    AnchorPointMm: opening.Position,
                    EstimatedWidthMm: 750,
                    EstimatedHeightMm: 350,
                    Priority: 2));
            }

            foreach (var wall in levelWalls)
            {
                var mid = new Point2((wall.Start.X + wall.End.X) * 0.5, (wall.Start.Y + wall.End.Y) * 0.5);
                tagRequests.Add(new TagPlacementRequest(
                    TargetId: wall.Id,
                    Kind: TagTargetKind.Wall,
                    AnchorPointMm: mid,
                    EstimatedWidthMm: 900,
                    EstimatedHeightMm: 350,
                    Priority: 3));
            }

            var obstacles = model.Columns
                .Where(c => string.Equals(c.LevelId, level.Id, StringComparison.Ordinal))
                .OrderBy(c => c.Id, StringComparer.Ordinal)
                .Select(c => new TagPlacementObstacle(
                    c.Id,
                    BoundingBox2D.FromCenterSize(c.Position, Math.Max(c.WidthMm, 200), Math.Max(c.DepthMm, 200))))
                .ToArray();

            var placements = _tagPlacer.PlaceTags(tagRequests, obstacles);
            totalChains += chains.Count;
            totalTags += placements.Count;
            unresolvedOverlaps += placements.Count(p => p.HasUnresolvedOverlap);

            levelPlans.Add(new LevelAnnotationPlan(level.Id, level.Name, chains, placements));
        }

        return new DimensionAndTagPlan(levelPlans, totalChains, totalTags, unresolvedOverlaps);
    }

    private static Point2 ComputeCentroid(IReadOnlyList<Point2> boundary)
    {
        if (boundary.Count == 0)
        {
            return new Point2(0, 0);
        }

        double sumX = 0;
        double sumY = 0;
        foreach (var pt in boundary)
        {
            sumX += pt.X;
            sumY += pt.Y;
        }

        return new Point2(sumX / boundary.Count, sumY / boundary.Count);
    }
}
