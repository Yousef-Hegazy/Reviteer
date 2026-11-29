using Clipper2Lib;
using NetTopologySuite.Geometries;
using NetTopologySuite.Operation.Polygonize;
using NetTopologySuite.Operation.Union;
using Reviteer.Contracts;

namespace Reviteer.GeometryEngine.Features.MultiStoryStacking;

internal sealed record PolygonWithHoles(IReadOnlyList<Point2> Exterior, IReadOnlyList<IReadOnlyList<Point2>> Holes);

internal static class PolygonGeometryHelper
{
    private const double ClipperScale = 1000.0; // 0.001 mm precision

    public static IReadOnlyList<PolygonWithHoles> PolygonizeWithHoles(
        IReadOnlyList<BoundarySegment> edges, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(edges);
        if (edges.Count == 0) return [];

        var factory = new GeometryFactory();
        var lines = new List<Geometry>(edges.Count);
        foreach (var edge in edges)
        {
            token.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(edge);
            ValidatePoint(edge.Start);
            ValidatePoint(edge.End);
            if (edge.Start != edge.End)
            {
                lines.Add(factory.CreateLineString(
                    [new Coordinate(edge.Start.X, edge.Start.Y), new Coordinate(edge.End.X, edge.End.Y)]));
            }
        }

        if (lines.Count == 0) return [];

        var noded = UnaryUnionOp.Union(lines);
        token.ThrowIfCancellationRequested();
        var polygonizer = new Polygonizer();
        polygonizer.Add(noded);

        var polygons = polygonizer.GetPolygons().Cast<Polygon>().ToArray();
        var rawResults = new List<PolygonWithHoles>(polygons.Length);
        var interiorRingKeys = new List<IReadOnlyList<Point2>>();

        foreach (var polygon in polygons)
        {
            token.ThrowIfCancellationRequested();
            var exterior = CanonicalRing(polygon.ExteriorRing.Coordinates);
            if (exterior.Count < 3) continue;

            var holes = new List<IReadOnlyList<Point2>>(polygon.NumInteriorRings);
            for (var i = 0; i < polygon.NumInteriorRings; i++)
            {
                var hole = CanonicalRing(polygon.GetInteriorRingN(i).Coordinates);
                if (hole.Count >= 3)
                {
                    holes.Add(hole);
                    interiorRingKeys.Add(hole);
                }
            }

            rawResults.Add(new PolygonWithHoles(exterior, holes));
        }

        // Polygonizer emits interior holes both as InteriorRings on the shell and as standalone polygons; keep shells only.
        var results = rawResults
            .Where(r => !interiorRingKeys.Any(h => CompareRing(r.Exterior, h) == 0))
            .ToList();

        results.Sort((a, b) => CompareRing(a.Exterior, b.Exterior));
        return results;
    }

    public static IReadOnlyList<IReadOnlyList<Point2>> UnionPolygons(
        IEnumerable<IReadOnlyList<Point2>> polygons, CancellationToken token)
    {
        var paths = ToPaths64(polygons, token);
        if (paths.Count == 0) return [];
        var union = Clipper.Union(paths, FillRule.NonZero);
        return FromPaths64OuterOnly(union, token);
    }

    public static IReadOnlyList<IReadOnlyList<Point2>> DifferencePolygons(
        IEnumerable<IReadOnlyList<Point2>> subject,
        IEnumerable<IReadOnlyList<Point2>> clip,
        CancellationToken token)
    {
        var subjectPaths = ToPaths64(subject, token);
        if (subjectPaths.Count == 0) return [];
        var clipPaths = ToPaths64(clip, token);
        if (clipPaths.Count == 0) return FromPaths64OuterOnly(subjectPaths, token);

        var diff = Clipper.Difference(subjectPaths, clipPaths, FillRule.NonZero);
        return FromPaths64OuterOnly(diff, token);
    }

    public static double IntersectionAreaMm2(
        IReadOnlyList<Point2> a, IReadOnlyList<Point2> b, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var pa = ToPath64(a);
        var pb = ToPath64(b);
        if (pa.Count < 3 || pb.Count < 3) return 0;
        var intersection = Clipper.Intersect([pa], [pb], FillRule.NonZero);
        if (intersection.Count == 0) return 0;
        return Math.Abs(Clipper.Area(intersection)) / (ClipperScale * ClipperScale);
    }

    public static IReadOnlyList<IReadOnlyList<Point2>> InsetLoops(
        IReadOnlyList<Point2> polygon, double insetMm, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (insetMm <= 0) return [CanonicalRing(polygon)];
        var path = ToPath64(EnsureCcw(polygon));
        if (path.Count < 3) return [];
        var inflated = Clipper.InflatePaths([path], -insetMm * ClipperScale, JoinType.Miter, EndType.Polygon, 4.0);
        return FromPaths64OuterOnly(inflated, token);
    }

    public static double SignedAreaMm2(IReadOnlyList<Point2> ring)
    {
        if (ring.Count < 3) return 0;
        double sum = 0;
        for (var i = 0; i < ring.Count; i++)
        {
            var a = ring[i];
            var b = ring[(i + 1) % ring.Count];
            sum += a.X * b.Y - b.X * a.Y;
        }
        return sum / 2.0;
    }

    public static IReadOnlyList<Point2> CanonicalRing(IEnumerable<Point2> points)
    {
        var list = points.Select(p =>
        {
            ValidatePoint(p);
            return new Point2(Round(p.X), Round(p.Y));
        }).ToList();

        if (list.Count > 1 && list[0] == list[^1])
            list.RemoveAt(list.Count - 1);

        // Remove consecutive duplicate vertices.
        for (var i = list.Count - 1; i > 0; i--)
        {
            if (list[i] == list[i - 1]) list.RemoveAt(i);
        }
        if (list.Count > 1 && list[0] == list[^1])
            list.RemoveAt(list.Count - 1);

        if (list.Count < 3) return Array.AsReadOnly(list.ToArray());

        // Orient CCW for deterministic outward normals, then rotate so the minimum (X, Y) vertex comes first.
        if (SignedAreaMm2(list) < 0)
            list.Reverse();

        var first = 0;
        for (var i = 1; i < list.Count; i++)
        {
            if (list[i].X < list[first].X || (list[i].X == list[first].X && list[i].Y < list[first].Y))
                first = i;
        }

        var ordered = new Point2[list.Count];
        for (var i = 0; i < list.Count; i++)
            ordered[i] = list[(first + i) % list.Count];

        return Array.AsReadOnly(ordered);
    }

    public static int CompareRing(IReadOnlyList<Point2>? a, IReadOnlyList<Point2>? b)
    {
        if (ReferenceEquals(a, b)) return 0;
        if (a is null) return -1;
        if (b is null) return 1;
        for (var i = 0; i < Math.Min(a.Count, b.Count); i++)
        {
            var c = a[i].X.CompareTo(b[i].X);
            if (c == 0) c = a[i].Y.CompareTo(b[i].Y);
            if (c != 0) return c;
        }
        return a.Count.CompareTo(b.Count);
    }

    public static void ValidatePoint(Point2 point)
    {
        ArgumentNullException.ThrowIfNull(point);
        if (!double.IsFinite(point.X) || !double.IsFinite(point.Y))
            throw new ArgumentException("Coordinates must be finite.");
    }

    public static void ValidatePoint(Point3 point)
    {
        ArgumentNullException.ThrowIfNull(point);
        if (!double.IsFinite(point.X) || !double.IsFinite(point.Y) || !double.IsFinite(point.Z))
            throw new ArgumentException("Coordinates must be finite.");
    }

    private static IReadOnlyList<Point2> CanonicalRing(Coordinate[] coordinates)
        => CanonicalRing(coordinates.Take(Math.Max(0, coordinates.Length - 1))
            .Select(c => new Point2(c.X, c.Y)));

    private static IReadOnlyList<Point2> EnsureCcw(IReadOnlyList<Point2> polygon)
        => SignedAreaMm2(polygon) < 0 ? polygon.Reverse().ToArray() : polygon;

    private static Paths64 ToPaths64(IEnumerable<IReadOnlyList<Point2>> polygons, CancellationToken token)
    {
        var paths = new Paths64();
        foreach (var poly in polygons)
        {
            token.ThrowIfCancellationRequested();
            var path = ToPath64(EnsureCcw(poly));
            if (path.Count >= 3) paths.Add(path);
        }
        return paths;
    }

    private static Path64 ToPath64(IReadOnlyList<Point2> polygon)
    {
        var path = new Path64(polygon.Count);
        foreach (var p in polygon)
        {
            ValidatePoint(p);
            path.Add(new Point64(Math.Round(p.X * ClipperScale), Math.Round(p.Y * ClipperScale)));
        }
        return path;
    }

    private static List<IReadOnlyList<Point2>> FromPaths64OuterOnly(Paths64 paths, CancellationToken token)
    {
        var result = new List<IReadOnlyList<Point2>>(paths.Count);
        foreach (var path in paths)
        {
            token.ThrowIfCancellationRequested();
            if (path.Count < 3) continue;
            var ring = CanonicalRing(path.Select(pt => new Point2(pt.X / ClipperScale, pt.Y / ClipperScale)));
            if (ring.Count >= 3 && Math.Abs(SignedAreaMm2(ring)) > 1.0)
                result.Add(ring);
        }
        result.Sort(CompareRing);
        return result;
    }

    public static double Hypot(double dx, double dy) => Math.Sqrt(dx * dx + dy * dy);

    private static double Round(double v) => v == 0 ? 0 : Math.Round(v, 6);
}
