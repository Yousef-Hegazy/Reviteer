using Reviteer.Contracts;

namespace Reviteer.GeometryEngine.Features.MultiStoryStacking;

internal static class RoofAndNajdiParapetSolver
{
    public static (
        IReadOnlyList<BuildingLevel> FinalLevels,
        IReadOnlyList<RoofElement> Roofs,
        IReadOnlyList<WallElement> ParapetWalls,
        IReadOnlyList<NajdiParapetSummary> Summaries) Solve(
        IReadOnlyList<AlignedFloorData> floors,
        IReadOnlyList<FloorSlab> allSlabs,
        MultiStoryStackingOptions options,
        CancellationToken token)
    {
        var levels = floors.Select(f => f.Resolved.Level).ToList();
        var roofs = new List<RoofElement>();
        var slabLookup = allSlabs
            .GroupBy(s => s.LevelId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(s => s.Boundary).ToArray(), StringComparer.Ordinal);

        var hasRoofLevel = floors.Any(f => f.Resolved.Role is FloorRole.Roof or FloorRole.Annex);
        var hasAnyExplicitRoofs = floors.Any(f =>
            f.ExplicitRoofs.Count > 0 || f.RoofFootprints.Count > 0 || f.RoofEdges.Count > 0);

        // 1. Collect explicit roofs and auto-populate dedicated Roof/Annex levels.
        for (var i = 0; i < floors.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var floor = floors[i];
            var levelId = floor.Resolved.Level.Id;
            var addedForLevel = 0;

            foreach (var r in floor.ExplicitRoofs)
            {
                roofs.Add(r with { LevelId = levelId });
                addedForLevel++;
            }

            foreach (var footprint in floor.RoofFootprints)
            {
                var ring = PolygonGeometryHelper.CanonicalRing(footprint);
                if (ring.Count < 3) continue;
                roofs.Add(new RoofElement(string.Empty, levelId, ring,
                    options.Defaults.RoofSlabThicknessMm, options.Defaults.RoofSlopePercent));
                addedForLevel++;
            }

            if (floor.RoofEdges.Count > 0)
            {
                foreach (var poly in PolygonGeometryHelper.PolygonizeWithHoles(floor.RoofEdges, token))
                {
                    roofs.Add(new RoofElement(string.Empty, levelId, poly.Exterior,
                        options.Defaults.RoofSlabThicknessMm, options.Defaults.RoofSlopePercent)
                    {
                        InnerBoundaries = poly.Holes
                    });
                    addedForLevel++;
                }
            }

            if (addedForLevel == 0 && options.AutoGenerateRoofs &&
                floor.Resolved.Role is FloorRole.Roof or FloorRole.Annex)
            {
                var derived = DeriveRoofBoundariesForLevel(floors, i, slabLookup, token);
                foreach (var boundary in derived)
                {
                    roofs.Add(new RoofElement(string.Empty, levelId, boundary,
                        options.Defaults.RoofSlabThicknessMm, options.Defaults.RoofSlopePercent));
                }
            }
        }

        // 2. Optionally synthesize a Roof level if requested and none was supplied.
        string? synthesizedRoofLevelId = null;
        if (!hasRoofLevel && !hasAnyExplicitRoofs && options.AutoGenerateRoofs && options.SynthesizeRoofLevelIfMissing)
        {
            var topIndex = floors.Count - 1;
            var topFloor = floors[topIndex];
            var resolvedList = floors.Select(f => f.Resolved).ToArray();
            var topHeight = LevelStackResolver.ResolveFloorHeight(resolvedList, topIndex, options.Defaults);
            var roofElev = Round(topFloor.Resolved.Level.ElevationMm + topHeight);
            synthesizedRoofLevelId = UniqueLevelId(levels, "level-roof");
            levels.Add(new BuildingLevel(synthesizedRoofLevelId, "Roof", roofElev));

            var topBoundaries = DeriveFootprintFromFloor(topFloor, slabLookup, token);
            foreach (var boundary in topBoundaries)
            {
                roofs.Add(new RoofElement(string.Empty, synthesizedRoofLevelId, boundary,
                    options.Defaults.RoofSlabThicknessMm, options.Defaults.RoofSlopePercent));
            }
        }

        // 3. Detect setback / terrace roofs on intermediate floors uncovered by the level directly above.
        var setbackRoofLevelIds = new HashSet<string>(StringComparer.Ordinal);
        if (options.AutoGenerateRoofs && options.DetectSetbackRoofs)
        {
            for (var i = 0; i < floors.Count - 1; i++)
            {
                token.ThrowIfCancellationRequested();
                var lower = floors[i];
                var upper = floors[i + 1];
                if (lower.Resolved.Role == FloorRole.Basement || upper.Resolved.Role is FloorRole.Roof or FloorRole.Annex)
                    continue;

                if (!slabLookup.TryGetValue(lower.Resolved.Level.Id, out var lowerSlabs) || lowerSlabs.Length == 0)
                    continue;
                if (!slabLookup.TryGetValue(upper.Resolved.Level.Id, out var upperSlabs) || upperSlabs.Length == 0)
                    continue;

                var setbacks = PolygonGeometryHelper.DifferencePolygons(lowerSlabs, upperSlabs, token);
                foreach (var terrace in setbacks)
                {
                    if (Math.Abs(PolygonGeometryHelper.SignedAreaMm2(terrace)) < options.MinShaftAreaMm2) continue;
                    // Setback terrace roof lives on the upper level (which forms the roof over the lower floor).
                    var targetLevelId = upper.Resolved.Level.Id;
                    setbackRoofLevelIds.Add(targetLevelId);
                    roofs.Add(new RoofElement(string.Empty, targetLevelId, terrace,
                        options.Defaults.RoofSlabThicknessMm, options.Defaults.RoofSlopePercent));
                }
            }
        }

        // 4. Generate Najdi parapets on roofs / explicit ParapetEdges.
        var (parapets, summaries) = BuildNajdiParapets(floors, roofs, setbackRoofLevelIds, options, token);
        return (levels, roofs, parapets, summaries);
    }

    private static IReadOnlyList<IReadOnlyList<Point2>> DeriveRoofBoundariesForLevel(
        IReadOnlyList<AlignedFloorData> floors,
        int roofFloorIndex,
        Dictionary<string, IReadOnlyList<Point2>[]> slabLookup,
        CancellationToken token)
    {
        var currentFloor = floors[roofFloorIndex];
        var ownSlabs = DeriveFootprintFromFloor(currentFloor, slabLookup, token);
        if (ownSlabs.Count > 0) return ownSlabs;

        if (roofFloorIndex > 0)
            return DeriveFootprintFromFloor(floors[roofFloorIndex - 1], slabLookup, token);

        return [];
    }

    private static IReadOnlyList<IReadOnlyList<Point2>> DeriveFootprintFromFloor(
        AlignedFloorData floor,
        Dictionary<string, IReadOnlyList<Point2>[]> slabLookup,
        CancellationToken token)
    {
        if (slabLookup.TryGetValue(floor.Resolved.Level.Id, out var slabs) && slabs.Length > 0)
            return PolygonGeometryHelper.UnionPolygons(slabs, token);

        if (floor.Walls.Count > 0)
        {
            var wallEdges = floor.Walls.Select(w => new BoundarySegment(w.Start, w.End)).ToArray();
            var polys = PolygonGeometryHelper.PolygonizeWithHoles(wallEdges, token).Select(p => p.Exterior).ToArray();
            if (polys.Length > 0)
                return PolygonGeometryHelper.UnionPolygons(polys, token);
        }

        return [];
    }

    private static (IReadOnlyList<WallElement> Parapets, IReadOnlyList<NajdiParapetSummary> Summaries) BuildNajdiParapets(
        IReadOnlyList<AlignedFloorData> floors,
        IReadOnlyList<RoofElement> roofs,
        HashSet<string> setbackRoofLevelIds,
        MultiStoryStackingOptions options,
        CancellationToken token)
    {
        var pOpts = options.Parapets;
        if (!pOpts.Enabled) return ([], []);

        var baseHeight = pOpts.BaseHeightMm ?? options.Defaults.ParapetHeightMm;
        var thickness = pOpts.ThicknessMm ?? options.Defaults.BoundaryWallThicknessMm;
        if (!double.IsFinite(baseHeight) || baseHeight <= 0)
            throw new ArgumentOutOfRangeException(nameof(options), "Parapet base height must be finite and positive.");
        if (!double.IsFinite(pOpts.StepHeightMm) || pOpts.StepHeightMm < 0)
            throw new ArgumentOutOfRangeException(nameof(options), "Parapet step height must be finite and non-negative.");
        if (!double.IsFinite(thickness) || thickness <= 0)
            throw new ArgumentOutOfRangeException(nameof(options), "Parapet thickness must be finite and positive.");
        if (!double.IsFinite(pOpts.BayModuleLengthMm) || pOpts.BayModuleLengthMm <= 0 ||
            !double.IsFinite(pOpts.MinSegmentLengthMm) || pOpts.MinSegmentLengthMm <= 0)
            throw new ArgumentOutOfRangeException(nameof(options), "Parapet module and minimum segment lengths must be positive.");

        var parapetWalls = new List<WallElement>();
        var summaries = new List<NajdiParapetSummary>();

        // Group roofs by level.
        var roofsByLevel = roofs.GroupBy(r => r.LevelId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(r => r.Boundary).ToArray(), StringComparer.Ordinal);

        // Explicit parapet edges on any floor.
        var explicitEdgesByLevel = floors.Where(f => f.ParapetEdges.Count > 0)
            .ToDictionary(f => f.Resolved.Level.Id, f => f.ParapetEdges, StringComparer.Ordinal);

        var allLevelIds = roofsByLevel.Keys.Concat(explicitEdgesByLevel.Keys)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(id => id, StringComparer.Ordinal);

        foreach (var levelId in allLevelIds)
        {
            token.ThrowIfCancellationRequested();
            if (!pOpts.IncludeSetbackTerraceParapets && setbackRoofLevelIds.Contains(levelId) &&
                !explicitEdgesByLevel.ContainsKey(levelId))
                continue;

            var levelSegments = new List<(Point2 Start, Point2 End)>();
            if (explicitEdgesByLevel.TryGetValue(levelId, out var explicitEdges))
            {
                foreach (var e in explicitEdges)
                {
                    if (PolygonGeometryHelper.Hypot(e.End.X - e.Start.X, e.End.Y - e.Start.Y) > 1e-6)
                        levelSegments.Add((e.Start, e.End));
                }
            }
            else if (roofsByLevel.TryGetValue(levelId, out var roofPolys))
            {
                var mergedRoofs = PolygonGeometryHelper.UnionPolygons(roofPolys, token);
                foreach (var roofPoly in mergedRoofs)
                {
                    var loops = pOpts.InsetToExteriorFace
                        ? PolygonGeometryHelper.InsetLoops(roofPoly, thickness / 2.0, token)
                        : [roofPoly];

                    foreach (var loop in loops)
                    {
                        for (var i = 0; i < loop.Count; i++)
                            levelSegments.Add((loop[i], loop[(i + 1) % loop.Count]));
                    }
                }
            }

            if (levelSegments.Count == 0) continue;

            var generatedForLevel = new List<WallElement>();
            foreach (var (start, end) in levelSegments)
            {
                token.ThrowIfCancellationRequested();
                generatedForLevel.AddRange(BuildSteppedNajdiEdge(
                    levelId, start, end, thickness, baseHeight, pOpts));
            }

            if (generatedForLevel.Count == 0) continue;
            parapetWalls.AddRange(generatedForLevel);

            var maxH = generatedForLevel.Max(w => w.HeightMm);
            var totalLen = generatedForLevel.Sum(w => PolygonGeometryHelper.Hypot(w.End.X - w.Start.X, w.End.Y - w.Start.Y));
            summaries.Add(new NajdiParapetSummary(
                levelId, pOpts.Style, Round(baseHeight), Round(maxH), generatedForLevel.Count, Round(totalLen)));
        }

        return (parapetWalls, summaries);
    }

    private static IEnumerable<WallElement> BuildSteppedNajdiEdge(
        string levelId,
        Point2 start,
        Point2 end,
        double thicknessMm,
        double baseHeightMm,
        NajdiParapetOptions opts)
    {
        // Canonicalize edge orientation before partitioning so stepping is 100% symmetric and deterministic.
        if (start.X > end.X || (start.X == end.X && start.Y > end.Y))
            (start, end) = (end, start);

        var dx = end.X - start.X;
        var dy = end.Y - start.Y;
        var length = PolygonGeometryHelper.Hypot(dx, dy);
        if (length <= 1e-6) yield break;

        if (opts.Style == NajdiParapetStyle.Contemporary || opts.StepHeightMm <= 0 || length < opts.MinSegmentLengthMm * 3)
        {
            yield return new WallElement(string.Empty, levelId, start, end, Round(thicknessMm), Round(baseHeightMm), WallRole.Parapet);
            yield break;
        }

        var heights = ComputeSteppedHeights(length, baseHeightMm, opts);
        var count = heights.Length;
        for (var i = 0; i < count; i++)
        {
            var t0 = (double)i / count;
            var t1 = (double)(i + 1) / count;
            var p0 = new Point2(Round(start.X + dx * t0), Round(start.Y + dy * t0));
            var p1 = new Point2(Round(start.X + dx * t1), Round(start.Y + dy * t1));
            yield return new WallElement(string.Empty, levelId, p0, p1, Round(thicknessMm), Round(heights[i]), WallRole.Parapet);
        }
    }

    private static double[] ComputeSteppedHeights(double length, double baseHeightMm, NajdiParapetOptions opts)
    {
        var maxCount = Math.Max(1, (int)Math.Floor(length / opts.MinSegmentLengthMm));

        if (opts.Style == NajdiParapetStyle.Traditional && maxCount >= 5)
        {
            // Odd count matching 4k + 1 produces a symmetric 3-tier Najdi stepped merlon wave with raised corners.
            var target = Math.Clamp((int)Math.Round(length / (opts.BayModuleLengthMm / 2.0)), 5, maxCount);
            var n = 5 + Math.Max(0, ((target - 5) / 4) * 4);
            while (n > maxCount && n >= 9) n -= 4;

            var mid = baseHeightMm + opts.StepHeightMm;
            var peak = baseHeightMm + 2.0 * opts.StepHeightMm;
            var heights = new double[n];
            for (var i = 0; i < n; i++)
            {
                heights[i] = (i % 4) switch
                {
                    0 => peak,
                    2 => baseHeightMm,
                    _ => mid
                };
            }
            return heights;
        }

        // Transitional (or short Traditional edge): symmetric odd-count 2-tier stepped parapet.
        var raw = Math.Clamp((int)Math.Round(length / opts.BayModuleLengthMm), 3, maxCount);
        var odd = raw % 2 == 0 ? raw - 1 : raw;
        if (odd < 3) return [baseHeightMm];

        var step = baseHeightMm + opts.StepHeightMm;
        var result = new double[odd];
        for (var i = 0; i < odd; i++)
            result[i] = i % 2 == 0 ? step : baseHeightMm;
        return result;
    }

    private static string UniqueLevelId(List<BuildingLevel> existing, string prefix)
    {
        var candidate = prefix;
        var suffix = 2;
        while (existing.Any(l => string.Equals(l.Id, candidate, StringComparison.Ordinal)))
            candidate = $"{prefix}-{suffix++}";
        return candidate;
    }

    private static double Round(double v) => v == 0 ? 0 : Math.Round(v, 6);
}
