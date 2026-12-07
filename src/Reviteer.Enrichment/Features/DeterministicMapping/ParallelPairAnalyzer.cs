using Reviteer.Contracts;

namespace Reviteer.Enrichment.Features.DeterministicMapping;

/// <summary>Counts and spacing of parallel line pairs among a layer's segments (wall faces are pairs ~100-500 mm apart).</summary>
public sealed record ParallelPairStats(int SegmentCount, int PairedSegmentCount, int PairCount, double MedianSpacingMm, double MinSpacingMm, double MaxSpacingMm)
{
    /// <summary>Sorted spacing of every pair found (capped by the analyzer's segment sample), for histograms.</summary>
    public IReadOnlyList<double> Spacings { get; init; } = [];
    public double PairedFraction => SegmentCount == 0 ? 0 : (double)PairedSegmentCount / SegmentCount;
    public static ParallelPairStats Empty { get; } = new(0, 0, 0, 0, 0, 0);
}

public static class ParallelPairAnalyzer
{
    public const double MinWallSpacingMm = 60;
    public const double MaxWallSpacingMm = 600;
    private const int MaxSegments = 1500;
    private const double AngleToleranceDeg = 2;

    private readonly record struct Seg(double X1, double Y1, double X2, double Y2, double Angle, double Length);

    public static ParallelPairStats Analyze(IEnumerable<CadEntity> entities)
    {
        var segments = Segments(entities).ToList();
        if (segments.Count > MaxSegments)
        {
            var step = (double)segments.Count / MaxSegments;
            segments = Enumerable.Range(0, MaxSegments).Select(i => segments[(int)(i * step)]).ToList();
        }
        if (segments.Count < 2) return ParallelPairStats.Empty with { SegmentCount = segments.Count };

        var paired = new bool[segments.Count];
        var spacings = new List<double>();
        var order = Enumerable.Range(0, segments.Count).OrderBy(i => segments[i].Angle).ToArray();
        for (var a = 0; a < order.Length; a++)
        {
            for (var b = a + 1; b < order.Length; b++)
            {
                var s = segments[order[a]];
                var t = segments[order[b]];
                if (t.Angle - s.Angle > AngleToleranceDeg) break;
                if (TrySpacing(s, t, out var spacing))
                {
                    paired[order[a]] = paired[order[b]] = true;
                    spacings.Add(spacing);
                }
            }
        }
        // Angles wrap at 180: also compare the extremes.
        for (var a = 0; a < order.Length && segments[order[a]].Angle < AngleToleranceDeg; a++)
        {
            for (var b = order.Length - 1; b > a && segments[order[b]].Angle > 180 - AngleToleranceDeg; b--)
            {
                if (TrySpacing(segments[order[a]], segments[order[b]], out var spacing))
                {
                    paired[order[a]] = paired[order[b]] = true;
                    spacings.Add(spacing);
                }
            }
        }
        if (spacings.Count == 0) return ParallelPairStats.Empty with { SegmentCount = segments.Count };
        spacings.Sort();
        return new(segments.Count, paired.Count(x => x), spacings.Count, spacings[spacings.Count / 2], spacings[0], spacings[^1]) { Spacings = spacings };
    }

    private static bool TrySpacing(Seg s, Seg t, out double spacing)
    {
        spacing = 0;
        var dx = Math.Cos(s.Angle * Math.PI / 180);
        var dy = Math.Sin(s.Angle * Math.PI / 180);
        // Perpendicular distance of t's midpoint from s's line, and overlap of the projections along s.
        var mx = (t.X1 + t.X2) / 2 - s.X1;
        var my = (t.Y1 + t.Y2) / 2 - s.Y1;
        var perpendicular = Math.Abs(mx * -dy + my * dx);
        if (perpendicular is < MinWallSpacingMm or > MaxWallSpacingMm) return false;
        var sLo = 0d;
        var sHi = s.Length;
        var p1 = (t.X1 - s.X1) * dx + (t.Y1 - s.Y1) * dy;
        var p2 = (t.X2 - s.X1) * dx + (t.Y2 - s.Y1) * dy;
        var overlap = Math.Min(sHi, Math.Max(p1, p2)) - Math.Max(sLo, Math.Min(p1, p2));
        if (overlap < 0.5 * Math.Min(s.Length, t.Length)) return false;
        spacing = perpendicular;
        return true;
    }

    private static IEnumerable<Seg> Segments(IEnumerable<CadEntity> entities)
    {
        foreach (var entity in entities)
        {
            var type = entity.Type.ToUpperInvariant();
            if (type is "LINE" && entity.Points.Count >= 2)
            {
                if (TryMake(entity.Points[0], entity.Points[1], out var seg)) yield return seg;
            }
            else if (type.Contains("POLYLINE", StringComparison.Ordinal))
            {
                var points = entity.Points;
                for (var i = 0; i + 1 < points.Count; i++)
                    if (TryMake(points[i], points[i + 1], out var seg)) yield return seg;
                if (entity.IsClosed == true && points.Count > 2 && TryMake(points[^1], points[0], out var closing)) yield return closing;
            }
        }
    }

    private static bool TryMake(Point3 a, Point3 b, out Seg seg)
    {
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        var length = Math.Sqrt(dx * dx + dy * dy);
        seg = default;
        if (!double.IsFinite(length) || length < 100) return false;
        var angle = Math.Atan2(dy, dx) * 180 / Math.PI;
        if (angle < 0) angle += 180;
        if (angle >= 180) angle -= 180;
        seg = new(a.X, a.Y, b.X, b.Y, angle, length);
        return true;
    }
}
