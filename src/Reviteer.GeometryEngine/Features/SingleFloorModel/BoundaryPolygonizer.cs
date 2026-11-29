using NetTopologySuite.Geometries;
using NetTopologySuite.Operation.Polygonize;
using NetTopologySuite.Operation.Union;
using Reviteer.Contracts;

namespace Reviteer.GeometryEngine.Features.SingleFloorModel;

internal static class BoundaryPolygonizer
{
    public static IReadOnlyList<IReadOnlyList<Point2>> Polygonize(IReadOnlyList<BoundarySegment> edges, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(edges);
        var factory = new GeometryFactory();
        var lines = new List<Geometry>(edges.Count);
        foreach (var edge in edges)
        {
            token.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(edge);
            Validate(edge.Start); Validate(edge.End);
            if (edge.Start != edge.End)
                lines.Add(factory.CreateLineString([new Coordinate(edge.Start.X, edge.Start.Y), new Coordinate(edge.End.X, edge.End.Y)]));
        }
        if (lines.Count == 0) return [];
        // Union nodes intersecting edges before polygonization and removes duplicate linework.
        var noded = UnaryUnionOp.Union(lines);
        token.ThrowIfCancellationRequested();
        var polygonizer = new Polygonizer();
        polygonizer.Add(noded);
        var polygons = new List<IReadOnlyList<Point2>>();
        foreach (var polygon in polygonizer.GetPolygons().Cast<Polygon>())
        {
            token.ThrowIfCancellationRequested();
            // The contract cannot represent holes; silently filling them would corrupt the model.
            if (polygon.NumInteriorRings != 0) throw new ArgumentException("Boundary polygons with holes are not supported by the model contract.", nameof(edges));
            polygons.Add(Canonical(polygon.ExteriorRing.Coordinates));
        }
        polygons.Sort(Compare);
        return polygons;
    }

    internal static IReadOnlyList<Point2> Canonical(Coordinate[] coordinates)
    {
        var points = coordinates.Take(coordinates.Length - 1).Select(c => new Point2(c.X == 0 ? 0 : c.X, c.Y == 0 ? 0 : c.Y)).ToArray();
        var first = Enumerable.Range(0, points.Length).OrderBy(i => points[i].X).ThenBy(i => points[i].Y).First();
        var forward = Enumerable.Range(0, points.Length).Select(i => points[(first + i) % points.Length]).ToArray();
        var reverse = Enumerable.Range(0, points.Length).Select(i => points[(first - i + points.Length) % points.Length]).ToArray();
        return Compare(forward, reverse) <= 0 ? forward : reverse;
    }
    private static int Compare(IReadOnlyList<Point2>? a, IReadOnlyList<Point2>? b)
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
    internal static void Validate(Point2 point)
    {
        ArgumentNullException.ThrowIfNull(point);
        if (!double.IsFinite(point.X) || !double.IsFinite(point.Y)) throw new ArgumentException("Coordinates must be finite.");
    }
}
