using Reviteer.Contracts;

namespace Reviteer.GeometryEngine.Features.MultiStoryStacking;

internal sealed record ControlPointAnchor(string Key, Point2 Position, string Label);

internal static class ControlPointAlignmentHelper
{
    private const double StructuralMatchToleranceMm = 50.0;

    private static readonly (string Token, string Key)[] CoreTextTokens =
    [
        ("مصعد", "core:elevator"),
        ("elevator", "core:elevator"),
        ("lift", "core:elevator"),
        ("درج", "core:stair"),
        ("سلم", "core:stair"),
        ("staircase", "core:stair"),
        ("stairs", "core:stair"),
        ("stair", "core:stair"),
        ("منور", "core:shaft"),
        ("shaft", "core:shaft")
    ];

    public static bool TryResolveControlPointTransform(
        ResolvedFloor floor,
        ResolvedFloor refFloor,
        AlignmentTransform refTransform,
        bool allowGridRotation,
        double toleranceMm,
        out AlignmentTransform transform,
        out FloorAlignmentReport report,
        out string? warning)
    {
        transform = AlignmentTransform.Identity;
        report = default!;
        warning = null;

        var floorAnchors = ExtractControlPoints(floor);
        var refAnchors = ExtractControlPoints(refFloor)
            .Select(a => a with { Position = refTransform.Apply(a.Position) })
            .ToArray();

        if (floorAnchors.Count == 0 || refAnchors.Length == 0)
            return false;

        var floorByKey = floorAnchors.GroupBy(a => a.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.OrdinalIgnoreCase);
        var refByKey = refAnchors.GroupBy(a => a.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.OrdinalIgnoreCase);

        var uniquePairs = new List<(Point2 Source, Point2 Target, string Label)>();
        foreach (var (key, fGroup) in floorByKey.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (fGroup.Length == 1 && refByKey.TryGetValue(key, out var rGroup) && rGroup.Length == 1)
            {
                uniquePairs.Add((fGroup[0].Position, rGroup[0].Position, fGroup[0].Label));
            }
        }

        if (uniquePairs.Count >= 2)
        {
            var pairs = uniquePairs.Select(p => (p.Source, p.Target)).ToArray();
            var (solved, pairResidual) = FloorAlignmentSolver.SolveRigidFromPairs(pairs, floor.Input.RotationDeg, allowGridRotation);
            var overlap = ComputeStructuralOverlap(floor, refFloor, refTransform, solved);
            var residual = overlap.HasReference ? Math.Max(pairResidual, overlap.MaxMatchedResidualMm) : pairResidual;
            var isAmbiguous = pairResidual > toleranceMm || (overlap.HasReference && overlap.MatchRate < 0.2);
            var labels = string.Join(", ", uniquePairs.Select(p => p.Label).Distinct(StringComparer.Ordinal));
            var evidence = overlap.HasReference
                ? $"Matched {uniquePairs.Count} core control points ({labels}); structural match {overlap.MatchedCount}/{overlap.TotalCount} ({overlap.MatchRate:P0})."
                : $"Matched {uniquePairs.Count} core control points ({labels}).";

            if (isAmbiguous)
            {
                warning = $"Level '{floor.Level.Id}' stair-core alignment is ambiguous or has high residual ({residual:F1} mm): {evidence}";
            }

            transform = solved;
            report = new FloorAlignmentReport(
                floor.Level.Id,
                AlignmentMethod.StairCore,
                Round(solved.Tx),
                Round(solved.Ty),
                Round(solved.RotationDeg),
                Round(residual),
                0,
                uniquePairs.Count + overlap.MatchedCount,
                isAmbiguous,
                evidence);
            return true;
        }

        if (uniquePairs.Count == 1)
        {
            var pair = uniquePairs[0];
            var solved = FloorAlignmentSolver.CreateFromBasePoints(pair.Source, floor.Input.RotationDeg, pair.Target);
            var overlap = ComputeStructuralOverlap(floor, refFloor, refTransform, solved);
            var residual = overlap.MatchedCount > 0 ? overlap.RmsMatchedResidualMm : 0;
            var isAmbiguous = overlap.HasReference && overlap.TotalCount >= 3 && overlap.MatchRate < 0.2;
            var evidence = overlap.HasReference
                ? $"Matched core anchor '{pair.Label}'; validated {overlap.MatchedCount}/{overlap.TotalCount} structural elements ({overlap.MatchRate:P0}, RMS {residual:F1} mm)."
                : $"Matched core anchor '{pair.Label}'.";

            if (isAmbiguous)
            {
                warning = $"Level '{floor.Level.Id}' single-anchor alignment ('{pair.Label}') had low structural overlap ({overlap.MatchRate:P0}).";
            }

            transform = solved;
            report = new FloorAlignmentReport(
                floor.Level.Id,
                AlignmentMethod.StairCore,
                Round(solved.Tx),
                Round(solved.Ty),
                Round(solved.RotationDeg),
                Round(residual),
                0,
                1 + overlap.MatchedCount,
                isAmbiguous,
                evidence);
            return true;
        }

        // Disambiguate multi-candidate keys using structural column/wall overlap.
        var candidates = new List<(AlignmentTransform Transform, StructuralOverlapResult Overlap, string Label)>();
        foreach (var (key, fGroup) in floorByKey.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (!refByKey.TryGetValue(key, out var rGroup)) continue;
            foreach (var fAnchor in fGroup)
            {
                foreach (var rAnchor in rGroup)
                {
                    if (candidates.Count >= 16) break;
                    var cand = FloorAlignmentSolver.CreateFromBasePoints(fAnchor.Position, floor.Input.RotationDeg, rAnchor.Position);
                    var overlap = ComputeStructuralOverlap(floor, refFloor, refTransform, cand);
                    candidates.Add((cand, overlap, fAnchor.Label));
                }
            }
        }

        if (candidates.Count == 0)
            return false;

        var ranked = candidates
            .OrderByDescending(c => c.Overlap.MatchRate)
            .ThenBy(c => c.Overlap.RmsMatchedResidualMm)
            .ToArray();
        var best = ranked[0];
        if (!best.Overlap.HasReference || best.Overlap.MatchRate < 0.25)
            return false;

        var runnerUpMargin = ranked.Length > 1 ? best.Overlap.MatchRate - ranked[1].Overlap.MatchRate : 1.0;
        var ambiguousCandidate = best.Overlap.MatchRate < 0.5 || runnerUpMargin < 0.15;
        var candEvidence = $"Selected '{best.Label}' among {ranked.Length} candidates; structural match {best.Overlap.MatchedCount}/{best.Overlap.TotalCount} ({best.Overlap.MatchRate:P0}).";
        if (ambiguousCandidate)
        {
            warning = $"Level '{floor.Level.Id}' control-point alignment is ambiguous ({candEvidence})";
        }

        transform = best.Transform;
        report = new FloorAlignmentReport(
            floor.Level.Id,
            AlignmentMethod.StairCore,
            Round(best.Transform.Tx),
            Round(best.Transform.Ty),
            Round(best.Transform.RotationDeg),
            Round(best.Overlap.RmsMatchedResidualMm),
            0,
            1 + best.Overlap.MatchedCount,
            ambiguousCandidate,
            candEvidence);
        return true;
    }

    public static (FloorAlignmentReport Report, string? Warning) ValidateFallbackReport(
        ResolvedFloor floor,
        ResolvedFloor refFloor,
        AlignmentTransform refTransform,
        AlignmentTransform transform,
        FloorAlignmentReport report)
    {
        var overlap = ComputeStructuralOverlap(floor, refFloor, refTransform, transform);
        if (!overlap.HasReference || overlap.TotalCount < 2 || overlap.MatchRate >= 0.25)
        {
            return (report, null);
        }

        var evidence = $"Fallback {report.Method} matched only {overlap.MatchedCount}/{overlap.TotalCount} structural elements ({overlap.MatchRate:P0}); no verified grid or stair-core control points.";
        var updated = report with
        {
            ResidualErrorMm = Round(overlap.NearestMinDistanceMm),
            IsAmbiguous = true,
            AlignmentEvidence = evidence
        };
        var warning = $"Level '{floor.Level.Id}' alignment is ambiguous: {evidence}";
        return (updated, warning);
    }

    private static List<ControlPointAnchor> ExtractControlPoints(ResolvedFloor floor)
    {
        var anchors = new List<ControlPointAnchor>();
        foreach (var stair in floor.Input.Stairs)
        {
            if (stair.Boundary.Count > 0)
                anchors.Add(new ControlPointAnchor("core:stair", Centroid(stair.Boundary), "Stair"));
        }

        foreach (var shaft in floor.Input.ShaftOpenings)
        {
            if (shaft.Boundary.Count > 0)
                anchors.Add(new ControlPointAnchor("core:shaft", Centroid(shaft.Boundary), "Shaft"));
        }

        foreach (var footprint in floor.Input.ShaftFootprints)
        {
            if (footprint.Count > 0)
                anchors.Add(new ControlPointAnchor("core:shaft", Centroid(footprint), "Shaft"));
        }

        if (floor.Input.CadGraph is { } graph)
        {
            foreach (var entity in graph.Entities)
            {
                if (entity.Points.Count == 0 || string.IsNullOrWhiteSpace(entity.Text))
                    continue;
                if (entity.Type is not ("TEXT" or "MTEXT" or "ATTRIB"))
                    continue;
                var text = entity.Text.Trim();
                foreach (var (token, key) in CoreTextTokens)
                {
                    if (text.Contains(token, StringComparison.OrdinalIgnoreCase))
                    {
                        anchors.Add(new ControlPointAnchor(key, new Point2(entity.Points[0].X, entity.Points[0].Y), text));
                        break;
                    }
                }
            }
        }

        return anchors;
    }

    private readonly record struct StructuralOverlapResult(
        bool HasReference,
        int MatchedCount,
        int TotalCount,
        double MatchRate,
        double RmsMatchedResidualMm,
        double MaxMatchedResidualMm,
        double NearestMinDistanceMm);

    private static StructuralOverlapResult ComputeStructuralOverlap(
        ResolvedFloor floor,
        ResolvedFloor refFloor,
        AlignmentTransform refTransform,
        AlignmentTransform floorTransform)
    {
        if (floor.Input.Columns.Count > 0 && refFloor.Input.Columns.Count > 0)
        {
            var refPts = refFloor.Input.Columns.Select(c => refTransform.Apply(c.Position)).ToArray();
            var srcPts = floor.Input.Columns.Select(c => floorTransform.Apply(c.Position)).ToArray();
            return MeasurePointOverlap(srcPts, refPts);
        }

        if (floor.Input.Walls.Count > 0 && refFloor.Input.Walls.Count > 0)
        {
            var refPts = refFloor.Input.Walls.Select(w => refTransform.Apply(Midpoint(w.Start, w.End))).ToArray();
            var srcPts = floor.Input.Walls.Select(w => floorTransform.Apply(Midpoint(w.Start, w.End))).ToArray();
            return MeasurePointOverlap(srcPts, refPts);
        }

        return new StructuralOverlapResult(false, 0, 0, 0, 0, 0, 0);
    }

    private static StructuralOverlapResult MeasurePointOverlap(Point2[] srcPts, Point2[] refPts)
    {
        var matched = 0;
        double sumSq = 0;
        double maxErr = 0;
        double minAny = double.MaxValue;

        foreach (var s in srcPts)
        {
            var best = double.MaxValue;
            foreach (var r in refPts)
            {
                var d = PolygonGeometryHelper.Hypot(s.X - r.X, s.Y - r.Y);
                if (d < best) best = d;
            }

            if (best < minAny) minAny = best;
            if (best <= StructuralMatchToleranceMm)
            {
                matched++;
                sumSq += best * best;
                if (best > maxErr) maxErr = best;
            }
        }

        var rms = matched > 0 ? Math.Sqrt(sumSq / matched) : 0;
        var rate = srcPts.Length > 0 ? (double)matched / srcPts.Length : 0;
        return new StructuralOverlapResult(true, matched, srcPts.Length, rate, rms, maxErr, minAny == double.MaxValue ? 0 : minAny);
    }

    private static Point2 Centroid(IReadOnlyList<Point2> pts)
        => new(pts.Average(p => p.X), pts.Average(p => p.Y));

    private static Point2 Midpoint(Point2 a, Point2 b)
        => new((a.X + b.X) / 2.0, (a.Y + b.Y) / 2.0);

    private static double Round(double v) => v == 0 ? 0 : Math.Round(v, 6);
}
