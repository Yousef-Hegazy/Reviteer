using Reviteer.Contracts;

namespace Reviteer.RevitBridge.Features.AnnotationPrototype;

/// <summary>
/// Pure geometric builder that projects, sorts, and deduplicates references into deterministic
/// chained dimension lines ready for Revit <c>ReferenceArray</c> generation.
/// </summary>
public interface IChainedDimensionLineBuilder
{
    /// <summary>
    /// Builds a single deterministic chained dimension plan from <paramref name="request"/>.
    /// </summary>
    PlannedDimensionChain BuildChain(DimensionChainRequest request);

    /// <summary>
    /// Builds perimeter exterior dimension chains (South, East, North, West) around <paramref name="planBoundsMm"/>.
    /// </summary>
    IReadOnlyList<PlannedDimensionChain> BuildExteriorChains(
        IReadOnlyList<DimensionReferenceCandidate> candidates,
        BoundingBox2D planBoundsMm,
        double elevationMm = 0.0,
        double? firstTierOffsetMm = null);

    /// <summary>
    /// Builds tiered non-overlapping perimeter chains (Detail tier, Grid tier, and Overall tier)
    /// around <paramref name="planBoundsMm"/>.
    /// </summary>
    IReadOnlyList<PlannedDimensionChain> BuildTieredExteriorChains(
        IReadOnlyList<DimensionReferenceCandidate> candidates,
        BoundingBox2D planBoundsMm,
        double elevationMm = 0.0);
}

/// <summary>
/// Default deterministic implementation of <see cref="IChainedDimensionLineBuilder"/>.
/// </summary>
public sealed class ChainedDimensionLineBuilder : IChainedDimensionLineBuilder
{
    private readonly AnnotationPrototypeOptions _options;

    public ChainedDimensionLineBuilder(AnnotationPrototypeOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        _options = options;
    }

    /// <inheritdoc />
    public PlannedDimensionChain BuildChain(DimensionChainRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.ChainId);
        ArgumentNullException.ThrowIfNull(request.LineOriginMm);
        ArgumentNullException.ThrowIfNull(request.LineDirectionMm);
        ArgumentNullException.ThrowIfNull(request.Candidates);

        var unitDirection = Normalize(request.LineDirectionMm, nameof(request.LineDirectionMm));
        var outwardNormal = request.OutwardNormalMm is not null
            ? Normalize(request.OutwardNormalMm, nameof(request.OutwardNormalMm))
            : GetDefaultOutwardNormal(request.Side, unitDirection);

        var projected = new List<ProjectedCandidate>(request.Candidates.Count);
        foreach (var candidate in request.Candidates)
        {
            ArgumentNullException.ThrowIfNull(candidate);
            ArgumentException.ThrowIfNullOrWhiteSpace(candidate.ReferenceKey);
            ArgumentNullException.ThrowIfNull(candidate.PointMm);

            var dx = candidate.PointMm.X - request.LineOriginMm.X;
            var dy = candidate.PointMm.Y - request.LineOriginMm.Y;
            var station = (dx * unitDirection.X) + (dy * unitDirection.Y);
            projected.Add(new ProjectedCandidate(candidate, station));
        }

        projected.Sort(CompareProjectedCandidates);

        var ordered = new List<ProjectedCandidate>(projected.Count);
        var seenKeys = new HashSet<string>(StringComparer.Ordinal);
        var deduplicated = 0;

        foreach (var item in projected)
        {
            if (!seenKeys.Add(item.Candidate.ReferenceKey))
            {
                deduplicated++;
                continue;
            }

            if (ordered.Count > 0)
            {
                var delta = item.StationMm - ordered[^1].StationMm;
                if (delta < _options.MinSegmentLengthMm)
                {
                    deduplicated++;
                    continue;
                }
            }

            ordered.Add(item);
        }

        var lineShiftX = outwardNormal.X * request.OffsetFromOriginMm;
        var lineShiftY = outwardNormal.Y * request.OffsetFromOriginMm;

        if (ordered.Count < 2)
        {
            var anchorStation = ordered.Count == 1 ? ordered[0].StationMm : 0.0;
            var anchorPoint = OffsetPoint(request.LineOriginMm, unitDirection, lineShiftX, lineShiftY, anchorStation);
            var singleRefs = ordered.Select(x => x.Candidate).ToArray();

            return new PlannedDimensionChain(
                ChainId: request.ChainId,
                Side: request.Side,
                ElevationMm: request.ElevationMm,
                LineStartMm: anchorPoint,
                LineEndMm: anchorPoint,
                LineDirectionMm: unitDirection,
                OrderedReferences: singleRefs,
                Segments: [],
                DeduplicatedCount: deduplicated);
        }

        var segments = new List<OrderedDimensionSegment>(ordered.Count - 1);
        for (var i = 0; i < ordered.Count - 1; i++)
        {
            var start = ordered[i];
            var end = ordered[i + 1];
            var startPt = OffsetPoint(request.LineOriginMm, unitDirection, lineShiftX, lineShiftY, start.StationMm);
            var endPt = OffsetPoint(request.LineOriginMm, unitDirection, lineShiftX, lineShiftY, end.StationMm);

            segments.Add(new OrderedDimensionSegment(
                StartReferenceKey: start.Candidate.ReferenceKey,
                EndReferenceKey: end.Candidate.ReferenceKey,
                StartStationMm: start.StationMm,
                EndStationMm: end.StationMm,
                LengthMm: end.StationMm - start.StationMm,
                StartPointOnLineMm: startPt,
                EndPointOnLineMm: endPt));
        }

        return new PlannedDimensionChain(
            ChainId: request.ChainId,
            Side: request.Side,
            ElevationMm: request.ElevationMm,
            LineStartMm: segments[0].StartPointOnLineMm,
            LineEndMm: segments[^1].EndPointOnLineMm,
            LineDirectionMm: unitDirection,
            OrderedReferences: ordered.Select(x => x.Candidate).ToArray(),
            Segments: segments,
            DeduplicatedCount: deduplicated);
    }

    /// <inheritdoc />
    public IReadOnlyList<PlannedDimensionChain> BuildExteriorChains(
        IReadOnlyList<DimensionReferenceCandidate> candidates,
        BoundingBox2D planBoundsMm,
        double elevationMm = 0.0,
        double? firstTierOffsetMm = null)
    {
        ArgumentNullException.ThrowIfNull(candidates);

        var offset = firstTierOffsetMm ?? _options.FirstChainOffsetMm;
        return BuildPerimeterTier(candidates, planBoundsMm, elevationMm, offset, tierName: "exterior");
    }

    /// <inheritdoc />
    public IReadOnlyList<PlannedDimensionChain> BuildTieredExteriorChains(
        IReadOnlyList<DimensionReferenceCandidate> candidates,
        BoundingBox2D planBoundsMm,
        double elevationMm = 0.0)
    {
        ArgumentNullException.ThrowIfNull(candidates);

        var baseOffset = _options.FirstChainOffsetMm;
        var spacing = _options.ChainTierSpacingMm;

        var detailCandidates = candidates
            .Where(c => c.Kind != DimensionTargetKind.Grid)
            .ToArray();
        var gridCandidates = candidates
            .Where(c => c.Kind == DimensionTargetKind.Grid)
            .ToArray();

        var chains = new List<PlannedDimensionChain>(12);

        if (detailCandidates.Length >= 2)
        {
            chains.AddRange(BuildPerimeterTier(detailCandidates, planBoundsMm, elevationMm, baseOffset, "detail"));
        }

        var gridOffset = detailCandidates.Length >= 2 ? baseOffset + spacing : baseOffset;
        if (gridCandidates.Length >= 2)
        {
            chains.AddRange(BuildPerimeterTier(gridCandidates, planBoundsMm, elevationMm, gridOffset, "grid"));
        }

        if (candidates.Count >= 2)
        {
            var overallOffset = baseOffset + ((detailCandidates.Length >= 2 ? 1 : 0) + (gridCandidates.Length >= 2 ? 1 : 0)) * spacing;
            chains.AddRange(BuildOverallPerimeterTier(candidates, planBoundsMm, elevationMm, overallOffset));
        }

        return chains;
    }

    private List<PlannedDimensionChain> BuildPerimeterTier(
        IReadOnlyList<DimensionReferenceCandidate> candidates,
        BoundingBox2D bounds,
        double elevationMm,
        double offsetMm,
        string tierName)
    {
        var specs = GetPerimeterSpecs(bounds);
        var result = new List<PlannedDimensionChain>(specs.Length);

        foreach (var spec in specs)
        {
            var chain = BuildChain(new DimensionChainRequest(
                ChainId: $"{spec.Side.ToString().ToLowerInvariant()}-{tierName}",
                Side: spec.Side,
                ElevationMm: elevationMm,
                LineOriginMm: spec.Origin,
                LineDirectionMm: spec.Direction,
                OffsetFromOriginMm: offsetMm,
                Candidates: candidates,
                OutwardNormalMm: spec.OutwardNormal));

            if (chain.OrderedReferences.Count >= 2)
            {
                result.Add(chain);
            }
        }

        return result;
    }

    private List<PlannedDimensionChain> BuildOverallPerimeterTier(
        IReadOnlyList<DimensionReferenceCandidate> candidates,
        BoundingBox2D bounds,
        double elevationMm,
        double offsetMm)
    {
        var specs = GetPerimeterSpecs(bounds);
        var result = new List<PlannedDimensionChain>(specs.Length);

        foreach (var spec in specs)
        {
            var fullChain = BuildChain(new DimensionChainRequest(
                ChainId: $"{spec.Side.ToString().ToLowerInvariant()}-overall",
                Side: spec.Side,
                ElevationMm: elevationMm,
                LineOriginMm: spec.Origin,
                LineDirectionMm: spec.Direction,
                OffsetFromOriginMm: offsetMm,
                Candidates: candidates,
                OutwardNormalMm: spec.OutwardNormal));

            if (fullChain.OrderedReferences.Count < 2)
            {
                continue;
            }

            var endpoints = new[]
            {
                fullChain.OrderedReferences[0],
                fullChain.OrderedReferences[^1]
            };

            var overall = BuildChain(new DimensionChainRequest(
                ChainId: $"{spec.Side.ToString().ToLowerInvariant()}-overall",
                Side: spec.Side,
                ElevationMm: elevationMm,
                LineOriginMm: spec.Origin,
                LineDirectionMm: spec.Direction,
                OffsetFromOriginMm: offsetMm,
                Candidates: endpoints,
                OutwardNormalMm: spec.OutwardNormal));

            if (overall.OrderedReferences.Count >= 2)
            {
                result.Add(overall);
            }
        }

        return result;
    }

    private static PerimeterSideSpec[] GetPerimeterSpecs(BoundingBox2D bounds) =>
    [
        new(DimensionSide.South, new Point2(bounds.MinX, bounds.MinY), new Point2(1, 0), new Point2(0, -1)),
        new(DimensionSide.East, new Point2(bounds.MaxX, bounds.MinY), new Point2(0, 1), new Point2(1, 0)),
        new(DimensionSide.North, new Point2(bounds.MinX, bounds.MaxY), new Point2(1, 0), new Point2(0, 1)),
        new(DimensionSide.West, new Point2(bounds.MinX, bounds.MinY), new Point2(0, 1), new Point2(-1, 0))
    ];

    private static int CompareProjectedCandidates(ProjectedCandidate left, ProjectedCandidate right)
    {
        var stationCmp = left.StationMm.CompareTo(right.StationMm);
        if (stationCmp != 0)
        {
            return stationCmp;
        }

        var kindCmp = left.Candidate.Kind.CompareTo(right.Candidate.Kind);
        if (kindCmp != 0)
        {
            return kindCmp;
        }

        return string.CompareOrdinal(left.Candidate.ReferenceKey, right.Candidate.ReferenceKey);
    }

    private static Point2 OffsetPoint(
        Point2 origin,
        Point2 unitDirection,
        double lineShiftX,
        double lineShiftY,
        double station)
        => new(
            origin.X + lineShiftX + (unitDirection.X * station),
            origin.Y + lineShiftY + (unitDirection.Y * station));

    private static Point2 Normalize(Point2 vector, string paramName)
    {
        var length = Math.Sqrt((vector.X * vector.X) + (vector.Y * vector.Y));
        if (!double.IsFinite(length) || length <= 1e-9)
        {
            throw new ArgumentException("Vector must have a finite, non-zero length.", paramName);
        }

        return new Point2(vector.X / length, vector.Y / length);
    }

    private static Point2 GetDefaultOutwardNormal(DimensionSide side, Point2 unitDirection)
        => side switch
        {
            DimensionSide.South => new Point2(0, -1),
            DimensionSide.East => new Point2(1, 0),
            DimensionSide.North => new Point2(0, 1),
            DimensionSide.West => new Point2(-1, 0),
            _ => new Point2(unitDirection.Y, -unitDirection.X)
        };

    private readonly record struct PerimeterSideSpec(
        DimensionSide Side,
        Point2 Origin,
        Point2 Direction,
        Point2 OutwardNormal);

    private readonly record struct ProjectedCandidate(
        DimensionReferenceCandidate Candidate,
        double StationMm);
}
