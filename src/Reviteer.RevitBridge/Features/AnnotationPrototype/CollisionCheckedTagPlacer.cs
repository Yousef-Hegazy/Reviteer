using Reviteer.Contracts;

namespace Reviteer.RevitBridge.Features.AnnotationPrototype;

/// <summary>
/// Pure geometric tag placer that resolves bounding-box collisions against static obstacles
/// and previously placed tags using deterministic concentric search rings.
/// </summary>
public interface ICollisionCheckedTagPlacer
{
    /// <summary>
    /// Places all requested tags without overlaps wherever feasible, returning results
    /// in the same index order as <paramref name="requests"/>.
    /// </summary>
    IReadOnlyList<TagPlacementResult> PlaceTags(
        IReadOnlyList<TagPlacementRequest> requests,
        IReadOnlyList<TagPlacementObstacle>? staticObstacles = null);
}

/// <summary>
/// Default deterministic implementation of <see cref="ICollisionCheckedTagPlacer"/>.
/// </summary>
public sealed class CollisionCheckedTagPlacer : ICollisionCheckedTagPlacer
{
    private static readonly Point2[] UnitDirections = BuildUnitDirections();
    private readonly AnnotationPrototypeOptions _options;

    public CollisionCheckedTagPlacer(AnnotationPrototypeOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        _options = options;
    }

    /// <inheritdoc />
    public IReadOnlyList<TagPlacementResult> PlaceTags(
        IReadOnlyList<TagPlacementRequest> requests,
        IReadOnlyList<TagPlacementObstacle>? staticObstacles = null)
    {
        ArgumentNullException.ThrowIfNull(requests);

        if (requests.Count == 0)
        {
            return [];
        }

        var indexedRequests = new List<IndexedRequest>(requests.Count);
        for (var i = 0; i < requests.Count; i++)
        {
            var req = requests[i];
            ArgumentNullException.ThrowIfNull(req);
            ArgumentException.ThrowIfNullOrWhiteSpace(req.TargetId);
            ArgumentNullException.ThrowIfNull(req.AnchorPointMm);
            indexedRequests.Add(new IndexedRequest(i, req));
        }

        indexedRequests.Sort(CompareRequests);

        var occupiedBoxes = new List<BoundingBox2D>((staticObstacles?.Count ?? 0) + requests.Count);
        if (staticObstacles is not null)
        {
            foreach (var obstacle in staticObstacles)
            {
                ArgumentNullException.ThrowIfNull(obstacle);
                occupiedBoxes.Add(obstacle.BoundsMm);
            }
        }

        var results = new TagPlacementResult[requests.Count];
        foreach (var entry in indexedRequests)
        {
            var placed = PlaceSingleTag(entry.Request, occupiedBoxes);
            occupiedBoxes.Add(placed.PlacedBoundsMm);
            results[entry.OriginalIndex] = placed;
        }

        return results;
    }

    private TagPlacementResult PlaceSingleTag(
        TagPlacementRequest request,
        IReadOnlyList<BoundingBox2D> occupiedBoxes)
    {
        var candidates = EnumerateCandidateCenters(request.AnchorPointMm);

        // Pass 1: Prefer collision-free placement inside HostBoundsMm when provided.
        if (request.HostBoundsMm is { } hostBounds)
        {
            for (var i = 0; i < candidates.Count; i++)
            {
                var center = candidates[i];
                if (!hostBounds.Contains(center))
                {
                    continue;
                }

                var box = BoundingBox2D.FromCenterSize(center, request.EstimatedWidthMm, request.EstimatedHeightMm);
                if (!HasCollision(box, occupiedBoxes))
                {
                    return CreateResult(request, center, box, hasUnresolvedOverlap: false, attemptIndex: i);
                }
            }
        }

        // Pass 2: Any collision-free placement across concentric search rings, plus minimum-overlap fallback.
        var bestFallbackIndex = 0;
        var bestFallbackCenter = candidates[0];
        var bestFallbackBox = BoundingBox2D.FromCenterSize(bestFallbackCenter, request.EstimatedWidthMm, request.EstimatedHeightMm);
        var bestOverlapScore = double.PositiveInfinity;

        for (var i = 0; i < candidates.Count; i++)
        {
            var center = candidates[i];
            var box = BoundingBox2D.FromCenterSize(center, request.EstimatedWidthMm, request.EstimatedHeightMm);
            var overlapScore = ComputeTotalOverlapScore(box, occupiedBoxes);

            if (overlapScore <= 0.0)
            {
                return CreateResult(request, center, box, hasUnresolvedOverlap: false, attemptIndex: i);
            }

            if (overlapScore < bestOverlapScore)
            {
                bestOverlapScore = overlapScore;
                bestFallbackIndex = i;
                bestFallbackCenter = center;
                bestFallbackBox = box;
            }
        }

        return CreateResult(request, bestFallbackCenter, bestFallbackBox, hasUnresolvedOverlap: true, attemptIndex: bestFallbackIndex);
    }

    private List<Point2> EnumerateCandidateCenters(Point2 anchor)
    {
        var centers = new List<Point2>(1 + (_options.MaxSearchRings * UnitDirections.Length))
        {
            anchor
        };

        for (var ring = 1; ring <= _options.MaxSearchRings; ring++)
        {
            var radius = ring * _options.RadialStepMm;
            foreach (var dir in UnitDirections)
            {
                centers.Add(new Point2(anchor.X + (dir.X * radius), anchor.Y + (dir.Y * radius)));
            }
        }

        return centers;
    }

    private bool HasCollision(BoundingBox2D candidate, IReadOnlyList<BoundingBox2D> occupiedBoxes)
    {
        var pad = _options.TagPaddingMm;
        for (var i = 0; i < occupiedBoxes.Count; i++)
        {
            if (candidate.Intersects(occupiedBoxes[i], pad))
            {
                return true;
            }
        }

        return false;
    }

    private double ComputeTotalOverlapScore(BoundingBox2D candidate, IReadOnlyList<BoundingBox2D> occupiedBoxes)
    {
        var pad = _options.TagPaddingMm;
        var expandedCandidate = pad > 0 ? candidate.Expand(pad * 0.5) : candidate;
        var total = 0.0;

        for (var i = 0; i < occupiedBoxes.Count; i++)
        {
            var occupied = pad > 0 ? occupiedBoxes[i].Expand(pad * 0.5) : occupiedBoxes[i];
            total += expandedCandidate.OverlapArea(occupied);
        }

        return total;
    }

    private TagPlacementResult CreateResult(
        TagPlacementRequest request,
        Point2 placedCenter,
        BoundingBox2D placedBounds,
        bool hasUnresolvedOverlap,
        int attemptIndex)
    {
        var dx = placedCenter.X - request.AnchorPointMm.X;
        var dy = placedCenter.Y - request.AnchorPointMm.Y;
        var displacement = Math.Sqrt((dx * dx) + (dy * dy));

        var wasDisplaced = displacement > 1e-3;
        var needsLeader = _options.EnableLeaderOnDisplacedTag
            && displacement >= _options.LeaderThresholdMm;

        return new TagPlacementResult(
            TargetId: request.TargetId,
            Kind: request.Kind,
            AnchorPointMm: request.AnchorPointMm,
            PlacedCenterMm: placedCenter,
            PlacedBoundsMm: placedBounds,
            WasDisplaced: wasDisplaced,
            NeedsLeader: needsLeader,
            HasUnresolvedOverlap: hasUnresolvedOverlap,
            CandidateAttemptIndex: attemptIndex);
    }

    private static int CompareRequests(IndexedRequest left, IndexedRequest right)
    {
        var priorityCmp = right.Request.Priority.CompareTo(left.Request.Priority);
        if (priorityCmp != 0)
        {
            return priorityCmp;
        }

        var kindCmp = left.Request.Kind.CompareTo(right.Request.Kind);
        if (kindCmp != 0)
        {
            return kindCmp;
        }

        var idCmp = string.CompareOrdinal(left.Request.TargetId, right.Request.TargetId);
        return idCmp != 0 ? idCmp : left.OriginalIndex.CompareTo(right.OriginalIndex);
    }

    private static Point2[] BuildUnitDirections()
    {
        // 16 deterministic directions: cardinals first (0, 90, 180, 270), diagonals next, then 22.5-degree intermediates.
        double[] anglesDeg =
        [
            0, 90, 180, 270,
            45, 135, 225, 315,
            22.5, 67.5, 112.5, 157.5, 202.5, 247.5, 292.5, 337.5
        ];

        var dirs = new Point2[anglesDeg.Length];
        for (var i = 0; i < anglesDeg.Length; i++)
        {
            var rad = anglesDeg[i] * (Math.PI / 180.0);
            dirs[i] = new Point2(Math.Cos(rad), Math.Sin(rad));
        }

        return dirs;
    }

    private readonly record struct IndexedRequest(int OriginalIndex, TagPlacementRequest Request);
}
