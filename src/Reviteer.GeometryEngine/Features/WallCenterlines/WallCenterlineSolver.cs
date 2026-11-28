using System.Collections.Concurrent;
using Clipper2Lib;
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

        return Task.Run(() => Solve(faces, options, cancellationToken), cancellationToken);
    }

    private static IReadOnlyList<WallCenterline> Solve(IReadOnlyList<WallFace> faces, WallCenterlineOptions options, CancellationToken token)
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
            foreach (var j in index.Query(search))
            {
                token.ThrowIfCancellationRequested();
                if (j <= i) continue;
                var result = Pair(segments[i], segments[j], options, sineTolerance);
                if (result is not null) results.Add(result);
            }
        });
        return results.Distinct().OrderBy(x => x.Start.X).ThenBy(x => x.Start.Y)
            .ThenBy(x => x.End.X).ThenBy(x => x.End.Y).ThenBy(x => x.ThicknessMm).ToArray();
    }

    private static WallCenterline? Pair(Segment a, Segment b, WallCenterlineOptions options, double sineTolerance)
    {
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
        var overlap = Clipper.Intersect(Rectangle(0, a.Length), Rectangle(Math.Min(p0, p1), Math.Max(p0, p1)), FillRule.NonZero, 3);
        if (overlap.Count == 0) return null;
        var min = overlap.SelectMany(path => path).Min(point => point.x);
        var max = overlap.SelectMany(path => path).Max(point => point.x);
        if (max - min < options.MinOverlapMm) return null;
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

    private static PathsD Rectangle(double min, double max) =>
        [new PathD { new(min, 0), new(max, 0), new(max, 1), new(min, 1) }];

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

