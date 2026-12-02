using NetTopologySuite.Geometries;
using NetTopologySuite.Index.Strtree;
using Reviteer.Contracts;

namespace Reviteer.GeometryEngine.Features.MultiStoryStacking;

internal sealed record FloorShaftCandidate(
    int FloorIndex,
    string LevelId,
    IReadOnlyList<Point2> Boundary,
    double AreaMm2,
    double? ExplicitHeightMm);

internal static class ShaftSolver
{
    public static (IReadOnlyList<FloorSlab> Slabs, IReadOnlyList<ShaftOpeningElement> Shafts) Solve(
        IReadOnlyList<AlignedFloorData> floors,
        MultiStoryStackingOptions options,
        CancellationToken token)
    {
        var allSlabs = new List<FloorSlab>();
        var candidatesByFloor = new List<List<FloorShaftCandidate>>(floors.Count);

        for (var i = 0; i < floors.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var floor = floors[i];
            var levelId = floor.Resolved.Level.Id;
            var floorSlabs = new List<FloorSlab>(floor.Slabs);
            var floorCandidates = new List<FloorShaftCandidate>();

            if (options.DetectShaftsFromSlabHoles)
            {
                foreach (var slab in floor.Slabs)
                {
                    foreach (var hole in slab.InnerBoundaries)
                        AddCandidateIfValid(floorCandidates, i, levelId, hole, null, options.MinShaftAreaMm2);
                }
            }

            // Polygonize raw slab edges; exterior loops become FloorSlabs and interior holes become shaft voids.
            if (floor.SlabEdges.Count > 0)
            {
                var polygonized = PolygonGeometryHelper.PolygonizeWithHoles(floor.SlabEdges, token);
                foreach (var poly in polygonized)
                {
                    floorSlabs.Add(new FloorSlab(string.Empty, levelId, poly.Exterior, options.Defaults.SlabThicknessMm)
                    {
                        InnerBoundaries = poly.Holes
                    });
                    if (options.DetectShaftsFromSlabHoles)
                    {
                        foreach (var hole in poly.Holes)
                            AddCandidateIfValid(floorCandidates, i, levelId, hole, null, options.MinShaftAreaMm2);
                    }
                }
            }

            // Explicit ShaftOpeningElements on this floor.
            foreach (var explicitShaft in floor.ExplicitShafts)
            {
                AddCandidateIfValid(floorCandidates, i, levelId, explicitShaft.Boundary,
                    explicitShaft.HeightMm > 0 ? explicitShaft.HeightMm : null, options.MinShaftAreaMm2);
            }

            // Explicit ShaftFootprints on this floor.
            foreach (var footprint in floor.ShaftFootprints)
            {
                AddCandidateIfValid(floorCandidates, i, levelId, footprint, null, options.MinShaftAreaMm2);
            }

            // Raw ShaftEdges (handles closed loops and X-crossed void boxes via Clipper Union).
            if (floor.ShaftEdges.Count > 0)
            {
                var rawPolys = PolygonGeometryHelper.PolygonizeWithHoles(floor.ShaftEdges, token)
                    .Select(p => p.Exterior)
                    .ToArray();
                var mergedPolys = PolygonGeometryHelper.UnionPolygons(rawPolys, token);
                foreach (var poly in mergedPolys)
                    AddCandidateIfValid(floorCandidates, i, levelId, poly, null, options.MinShaftAreaMm2);
            }

            floorCandidates.Sort((a, b) => PolygonGeometryHelper.CompareRing(a.Boundary, b.Boundary));
            allSlabs.AddRange(floorSlabs);
            candidatesByFloor.Add(floorCandidates);
        }

        var resolvedShafts = options.MergeVerticalShafts
            ? MergeAcrossLevels(floors, candidatesByFloor, options, token)
            : EmitPerLevel(floors, candidatesByFloor, options.Defaults, token);

        return (allSlabs, resolvedShafts);
    }

    private static void AddCandidateIfValid(
        List<FloorShaftCandidate> list,
        int floorIndex,
        string levelId,
        IReadOnlyList<Point2> rawBoundary,
        double? explicitHeightMm,
        double minAreaMm2)
    {
        var ring = PolygonGeometryHelper.CanonicalRing(rawBoundary);
        if (ring.Count < 3) return;
        var area = Math.Abs(PolygonGeometryHelper.SignedAreaMm2(ring));
        if (area < minAreaMm2) return;
        list.Add(new FloorShaftCandidate(floorIndex, levelId, ring, area, explicitHeightMm));
    }

    private static List<ShaftOpeningElement> EmitPerLevel(
        IReadOnlyList<AlignedFloorData> floors,
        List<List<FloorShaftCandidate>> candidatesByFloor,
        FirmProfileDefaults defaults,
        CancellationToken token)
    {
        var resolvedFloors = floors.Select(f => f.Resolved).ToArray();
        var results = new List<ShaftOpeningElement>();
        for (var i = 0; i < floors.Count; i++)
        {
            var storyHeight = LevelStackResolver.ResolveFloorHeight(resolvedFloors, i, defaults);
            foreach (var c in candidatesByFloor[i])
            {
                token.ThrowIfCancellationRequested();
                results.Add(new ShaftOpeningElement(string.Empty, c.LevelId, c.Boundary,
                    Round(c.ExplicitHeightMm ?? storyHeight)));
            }
        }
        return results;
    }

    private static List<ShaftOpeningElement> MergeAcrossLevels(
        IReadOnlyList<AlignedFloorData> floors,
        List<List<FloorShaftCandidate>> candidatesByFloor,
        MultiStoryStackingOptions options,
        CancellationToken token)
    {
        var resolvedFloors = floors.Select(f => f.Resolved).ToArray();
        var consumed = candidatesByFloor.Select(c => new bool[c.Count]).ToArray();

        // Build spatial indexes per floor for fast O(N log N) overlap lookup across consecutive levels.
        var indexes = new STRtree<int>[floors.Count];
        for (var f = 0; f < floors.Count; f++)
        {
            var tree = new STRtree<int>();
            for (var j = 0; j < candidatesByFloor[f].Count; j++)
                tree.Insert(Bounds(candidatesByFloor[f][j].Boundary), j);
            tree.Build();
            indexes[f] = tree;
        }

        var results = new List<ShaftOpeningElement>();
        for (var startFloor = 0; startFloor < floors.Count; startFloor++)
        {
            for (var cIdx = 0; cIdx < candidatesByFloor[startFloor].Count; cIdx++)
            {
                token.ThrowIfCancellationRequested();
                if (consumed[startFloor][cIdx]) continue;
                consumed[startFloor][cIdx] = true;

                var root = candidatesByFloor[startFloor][cIdx];
                var endFloor = startFloor;
                var maxExplicitEndElev = root.ExplicitHeightMm is { } eh
                    ? resolvedFloors[startFloor].Level.ElevationMm + eh
                    : (double?)null;

                var currentPoly = root.Boundary;
                var currentArea = root.AreaMm2;

                for (var nextFloor = startFloor + 1; nextFloor < floors.Count; nextFloor++)
                {
                    var matchIdx = FindBestOverlapMatch(
                        currentPoly, currentArea,
                        candidatesByFloor[nextFloor], consumed[nextFloor], indexes[nextFloor],
                        options.ShaftOverlapThreshold, token);

                    if (matchIdx < 0) break;

                    consumed[nextFloor][matchIdx] = true;
                    endFloor = nextFloor;
                    var matched = candidatesByFloor[nextFloor][matchIdx];
                    if (matched.ExplicitHeightMm is { } meh)
                    {
                        var candidateEnd = resolvedFloors[nextFloor].Level.ElevationMm + meh;
                        maxExplicitEndElev = maxExplicitEndElev is null ? candidateEnd : Math.Max(maxExplicitEndElev.Value, candidateEnd);
                    }
                    currentPoly = matched.Boundary;
                    currentArea = matched.AreaMm2;
                }

                var baseElev = resolvedFloors[startFloor].Level.ElevationMm;
                var topFloorHeight = resolvedFloors[endFloor].Role == FloorRole.Roof
                    ? options.Defaults.RoofSlabThicknessMm
                    : LevelStackResolver.ResolveFloorHeight(resolvedFloors, endFloor, options.Defaults);
                var computedEndElev = resolvedFloors[endFloor].Level.ElevationMm + topFloorHeight;
                var finalEndElev = maxExplicitEndElev is null ? computedEndElev : Math.Max(computedEndElev, maxExplicitEndElev.Value);

                results.Add(new ShaftOpeningElement(
                    string.Empty,
                    root.LevelId,
                    root.Boundary,
                    Round(Math.Max(1.0, finalEndElev - baseElev)))
                {
                    TopLevelId = endFloor > startFloor ? resolvedFloors[endFloor].Level.Id : null,
                    BaseOffsetMm = 0,
                    TopOffsetMm = endFloor > startFloor ? Round(topFloorHeight) : 0
                });
            }
        }

        return results;
    }

    private static int FindBestOverlapMatch(
        IReadOnlyList<Point2> targetPoly,
        double targetArea,
        List<FloorShaftCandidate> nextCandidates,
        bool[] nextConsumed,
        STRtree<int> nextIndex,
        double threshold,
        CancellationToken token)
    {
        if (nextCandidates.Count == 0) return -1;

        var bestIdx = -1;
        var bestRatio = 0.0;
        var env = Bounds(targetPoly);
        foreach (var candidateIdx in nextIndex.Query(env).Order())
        {
            token.ThrowIfCancellationRequested();
            if (nextConsumed[candidateIdx]) continue;
            var candidate = nextCandidates[candidateIdx];
            var interArea = PolygonGeometryHelper.IntersectionAreaMm2(targetPoly, candidate.Boundary, token);
            var minArea = Math.Min(targetArea, candidate.AreaMm2);
            if (minArea <= 0) continue;
            var ratio = interArea / minArea;
            if (ratio >= threshold && ratio > bestRatio)
            {
                bestRatio = ratio;
                bestIdx = candidateIdx;
            }
        }

        return bestIdx;
    }

    private static Envelope Bounds(IReadOnlyList<Point2> poly)
    {
        var minX = poly.Min(p => p.X);
        var maxX = poly.Max(p => p.X);
        var minY = poly.Min(p => p.Y);
        var maxY = poly.Max(p => p.Y);
        return new Envelope(minX, maxX, minY, maxY);
    }

    private static double Round(double v) => Math.Round(v, 6);
}
