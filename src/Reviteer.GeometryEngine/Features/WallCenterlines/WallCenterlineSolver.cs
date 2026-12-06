using System.Collections.Concurrent;
using NetTopologySuite.Geometries;
using NetTopologySuite.Index.Strtree;
using Reviteer.Contracts;

namespace Reviteer.GeometryEngine.Features.WallCenterlines;

public sealed record WallFace(Point2 Start, Point2 End);
public sealed record WallCenterline(Point2 Start, Point2 End, double ThicknessMm, double OrientationDeg);

public sealed record WallCenterlineOptions
{
    public double MinThicknessMm { get; init; } = 50;
    public double MaxThicknessMm { get; init; } = 500;
    public double ParallelToleranceDeg { get; init; } = 0.1;
    public double MinOverlapMm { get; init; } = 1;
}

public sealed class WallCenterlineSolver
{
    private const double CoalescePerpendicularToleranceMm = 1.0;
    private const double CoalesceThicknessToleranceMm = 2.0;
    private const double CoalesceMinOverlapMm = 1e-3;

    public Task<IReadOnlyList<WallCenterline>> SolveAsync(
        IReadOnlyList<WallFace> faces, WallCenterlineOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(faces);
        options ??= new WallCenterlineOptions();
        if (!double.IsFinite(options.MinThicknessMm) || !double.IsFinite(options.MaxThicknessMm) ||
            !double.IsFinite(options.ParallelToleranceDeg) || !double.IsFinite(options.MinOverlapMm) ||
            options.MinThicknessMm <= 0 || options.MaxThicknessMm < options.MinThicknessMm ||
            options.ParallelToleranceDeg < 0 || options.ParallelToleranceDeg >= 90 || options.MinOverlapMm <= 0)
            throw new ArgumentOutOfRangeException(nameof(options));

        return Task.Run<IReadOnlyList<WallCenterline>>(() => Solve(faces, options, cancellationToken), cancellationToken);
    }

    private static WallCenterline[] Solve(IReadOnlyList<WallFace> faces, WallCenterlineOptions options, CancellationToken token)
    {
        var segments = new List<Segment>(faces.Count);
        foreach (var face in faces)
        {
            token.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(face);
            ArgumentNullException.ThrowIfNull(face.Start);
            ArgumentNullException.ThrowIfNull(face.End);
            if (!double.IsFinite(face.Start.X) || !double.IsFinite(face.Start.Y) ||
                !double.IsFinite(face.End.X) || !double.IsFinite(face.End.Y))
                throw new ArgumentException("Face coordinates must be finite.", nameof(faces));
            var segment = Segment.Create(face);
            if (segment.Length > 0) segments.Add(segment);
        }
        segments.Sort(Segment.Compare);
        var index = new STRtree<int>();
        for (var i = 0; i < segments.Count; i++) index.Insert(segments[i].Bounds, i);
        index.Build();
        var results = new ConcurrentBag<WallCenterline>();
        var sineTolerance = Math.Sin(options.ParallelToleranceDeg * Math.PI / 180);
        Parallel.For(0, segments.Count, new ParallelOptions { CancellationToken = token }, i =>
        {
            var search = new Envelope(segments[i].Bounds);
            search.ExpandBy(options.MaxThicknessMm);
            var localCandidates = index.Query(search);
            foreach (var j in localCandidates)
            {
                token.ThrowIfCancellationRequested();
                if (j <= i) continue;
                var result = Pair(i, j, segments, localCandidates, options, sineTolerance);
                if (result is not null) results.Add(result);
            }
        });
        var ordered = results.Distinct().OrderBy(x => x.Start.X).ThenBy(x => x.Start.Y)
            .ThenBy(x => x.End.X).ThenBy(x => x.End.Y).ThenBy(x => x.ThicknessMm).ToArray();
        var coalesceSineTolerance = Math.Max(1e-9, Math.Sin(Math.Min(89.0, options.ParallelToleranceDeg * 2) * Math.PI / 180));
        return CoalesceCollinearOverlaps(ordered, coalesceSineTolerance, token);
    }

    private static WallCenterline[] CoalesceCollinearOverlaps(
        WallCenterline[] ordered, double sineTolerance, CancellationToken token)
    {
        if (ordered.Length <= 1) return ordered;

        var items = ordered.Select(line =>
        {
            var dx = line.End.X - line.Start.X;
            var dy = line.End.Y - line.Start.Y;
            var length = Math.Sqrt(dx * dx + dy * dy);
            return (Line: line, Length: length, Ux: length > 0 ? dx / length : 0, Uy: length > 0 ? dy / length : 0);
        })
        .Where(x => x.Length > 0)
        .OrderByDescending(x => x.Length)
        .ThenBy(x => x.Line.Start.X).ThenBy(x => x.Line.Start.Y)
        .ThenBy(x => x.Line.End.X).ThenBy(x => x.Line.End.Y)
        .ThenBy(x => x.Line.ThicknessMm)
        .ToArray();

        var consumed = new bool[items.Length];
        var itemIndex = new STRtree<int>();
        for (var k = 0; k < items.Length; k++)
        {
            var l = items[k].Line;
            itemIndex.Insert(new Envelope(l.Start.X, l.End.X, l.Start.Y, l.End.Y), k);
        }
        itemIndex.Build();
        var coalesced = new List<WallCenterline>(items.Length);

        for (var i = 0; i < items.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            if (consumed[i]) continue;
            consumed[i] = true;

            var anchor = items[i];
            var ux = anchor.Ux;
            var uy = anchor.Uy;
            var ox = anchor.Line.Start.X;
            var oy = anchor.Line.Start.Y;
            var minT = 0.0;
            var maxT = anchor.Length;
            var mergedAny = false;

            bool mergedInPass;
            do
            {
                mergedInPass = false;
                // Candidates lie within the perpendicular tolerance of the anchor line and overlap its extent,
                // so they must intersect the extent's envelope expanded by that tolerance.
                var extent = new Envelope(ox + ux * minT, ox + ux * maxT, oy + uy * minT, oy + uy * maxT);
                extent.ExpandBy(CoalescePerpendicularToleranceMm * 1.5);
                var nearby = itemIndex.Query(extent).ToArray();
                Array.Sort(nearby);
                foreach (var j in nearby)
                {
                    token.ThrowIfCancellationRequested();
                    if (consumed[j]) continue;

                    var cand = items[j];
                    if (Math.Abs(cand.Line.ThicknessMm - anchor.Line.ThicknessMm) > CoalesceThicknessToleranceMm) continue;
                    if (Math.Abs(ux * cand.Uy - uy * cand.Ux) > sineTolerance) continue;

                    var d0 = Math.Abs((cand.Line.Start.X - ox) * uy - (cand.Line.Start.Y - oy) * ux);
                    var d1 = Math.Abs((cand.Line.End.X - ox) * uy - (cand.Line.End.Y - oy) * ux);
                    if (d0 > CoalescePerpendicularToleranceMm || d1 > CoalescePerpendicularToleranceMm) continue;

                    var t0 = (cand.Line.Start.X - ox) * ux + (cand.Line.Start.Y - oy) * uy;
                    var t1 = (cand.Line.End.X - ox) * ux + (cand.Line.End.Y - oy) * uy;
                    var candMin = Math.Min(t0, t1);
                    var candMax = Math.Max(t0, t1);
                    if (Math.Min(maxT, candMax) - Math.Max(minT, candMin) < CoalesceMinOverlapMm) continue;

                    minT = Math.Min(minT, candMin);
                    maxT = Math.Max(maxT, candMax);
                    consumed[j] = true;
                    mergedInPass = true;
                    mergedAny = true;
                }
            } while (mergedInPass);

            if (!mergedAny)
            {
                coalesced.Add(anchor.Line);
                continue;
            }

            var start = minT == 0.0 ? anchor.Line.Start : new Point2(ox + ux * minT, oy + uy * minT);
            var end = maxT == anchor.Length ? anchor.Line.End : new Point2(ox + ux * maxT, oy + uy * maxT);
            if (start.X > end.X || (start.X == end.X && start.Y > end.Y)) (start, end) = (end, start);
            var angle = Math.Atan2(end.Y - start.Y, end.X - start.X) * 180 / Math.PI;
            if (angle < 0) angle += 180;
            coalesced.Add(new WallCenterline(start, end, anchor.Line.ThicknessMm, angle));
        }

        return coalesced.Distinct().OrderBy(x => x.Start.X).ThenBy(x => x.Start.Y)
            .ThenBy(x => x.End.X).ThenBy(x => x.End.Y).ThenBy(x => x.ThicknessMm).ToArray();
    }

    private static WallCenterline? Pair(
        int i, int j, List<Segment> segments, IList<int> localCandidates, WallCenterlineOptions options, double sineTolerance)
    {
        var a = segments[i];
        var b = segments[j];
        var cross = a.Ux * b.Uy - a.Uy * b.Ux;
        if (Math.Abs(cross) > sineTolerance) return null;
        // A near-parallel face must remain within the same thickness tolerance at both ends.
        var d0 = (b.Start.X - a.Start.X) * -a.Uy + (b.Start.Y - a.Start.Y) * a.Ux;
        var d1 = (b.End.X - a.Start.X) * -a.Uy + (b.End.Y - a.Start.Y) * a.Ux;
        if (d0 * d1 <= 0) return null;
        var thickness = (Math.Abs(d0) + Math.Abs(d1)) / 2;
        if (thickness < options.MinThicknessMm || thickness > options.MaxThicknessMm) return null;
        var p0 = (b.Start.X - a.Start.X) * a.Ux + (b.Start.Y - a.Start.Y) * a.Uy;
        var p1 = (b.End.X - a.Start.X) * a.Ux + (b.End.Y - a.Start.Y) * a.Uy;
        // Intersect projected face extents at millimetre precision, avoiding false overlap at a shared endpoint.
        var min = Math.Round(Math.Max(0, Math.Min(p0, p1)), 3);
        var max = Math.Round(Math.Min(a.Length, Math.Max(p0, p1)), 3);
        if (max <= min || max - min < options.MinOverlapMm) return null;
        if (HasInterveningFace(i, j, a, d0, d1, min, max, segments, localCandidates, options, sineTolerance)) return null;
        Point2 Middle(double t)
        {
            var fraction = (t - p0) / (p1 - p0);
            var distance = d0 + (d1 - d0) * fraction;
            return new Point2(a.Start.X + a.Ux * t - a.Uy * distance / 2, a.Start.Y + a.Uy * t + a.Ux * distance / 2);
        }
        var start = Middle(min);
        var end = Middle(max);
        if (start.X > end.X || (start.X == end.X && start.Y > end.Y)) (start, end) = (end, start);
        var angle = Math.Atan2(end.Y - start.Y, end.X - start.X) * 180 / Math.PI;
        if (angle < 0) angle += 180;
        return new WallCenterline(start, end, thickness, angle);
    }

    private static bool HasInterveningFace(
        int i, int j, Segment a, double d0, double d1, double min, double max,
        List<Segment> segments, IList<int> localCandidates, WallCenterlineOptions options, double sineTolerance)
    {
        const double edgeMarginMm = 5.0;
        var sign = d0 > 0 ? 1.0 : -1.0;
        var limit = Math.Min(Math.Abs(d0), Math.Abs(d1)) - edgeMarginMm;
        if (limit <= edgeMarginMm) return false;
        var occludeSineTol = Math.Max(1e-9, Math.Min(0.5, sineTolerance * 2));
        foreach (var k in localCandidates)
        {
            if (k == i || k == j) continue;
            var c = segments[k];
            if (Math.Abs(a.Ux * c.Uy - a.Uy * c.Ux) > occludeSineTol) continue;
            var cd0 = ((c.Start.X - a.Start.X) * -a.Uy + (c.Start.Y - a.Start.Y) * a.Ux) * sign;
            var cd1 = ((c.End.X - a.Start.X) * -a.Uy + (c.End.Y - a.Start.Y) * a.Ux) * sign;
            if (cd0 <= edgeMarginMm || cd1 <= edgeMarginMm || cd0 >= limit || cd1 >= limit) continue;
            var cp0 = (c.Start.X - a.Start.X) * a.Ux + (c.Start.Y - a.Start.Y) * a.Uy;
            var cp1 = (c.End.X - a.Start.X) * a.Ux + (c.End.Y - a.Start.Y) * a.Uy;
            if (Math.Min(max, Math.Max(cp0, cp1)) - Math.Max(min, Math.Min(cp0, cp1)) >= options.MinOverlapMm)
                return true;
        }
        return false;
    }

    private sealed record Segment(Point2 Start, Point2 End, double Length, double Ux, double Uy, Envelope Bounds)
    {
        public static Segment Create(WallFace face)
        {
            var start = face.Start;
            var end = face.End;
            if (start.X > end.X || (start.X == end.X && start.Y > end.Y)) (start, end) = (end, start);
            var dx = end.X - start.X;
            var dy = end.Y - start.Y;
            var length = Math.Sqrt(dx * dx + dy * dy);
            return new Segment(start, end, length, length == 0 ? 0 : dx / length, length == 0 ? 0 : dy / length,
                new Envelope(start.X, end.X, start.Y, end.Y));
        }
        public static int Compare(Segment a, Segment b)
        {
            var c = a.Start.X.CompareTo(b.Start.X);
            if (c == 0) c = a.Start.Y.CompareTo(b.Start.Y);
            if (c == 0) c = a.End.X.CompareTo(b.End.X);
            return c == 0 ? a.End.Y.CompareTo(b.End.Y) : c;
        }
    }
}

