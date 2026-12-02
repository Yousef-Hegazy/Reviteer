using Reviteer.Contracts;
using Reviteer.GeometryEngine.Features.WallCenterlines;

namespace Reviteer.GeometryEngine.Features.SingleFloorModel;

// Resolves block-local coordinates through every insert, including each definition's base point.
internal static class CadColumnFootprints
{
    public static IReadOnlyList<ColumnFootprint> Extract(RawCadGraph graph, IReadOnlyList<string> layers, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(layers);
        if (!string.Equals(graph.Units, "mm", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("CAD graph must be normalized to millimetres.", nameof(graph));
        var definitions = graph.Blocks.ToDictionary(b => b.Name, StringComparer.OrdinalIgnoreCase);
        var selected = new HashSet<string>(layers, StringComparer.OrdinalIgnoreCase);
        var result = new List<ColumnFootprint>();
        foreach (var entity in graph.Entities)
        {
            token.ThrowIfCancellationRequested();
            if (selected.Contains(entity.Layer)) Visit(entity, Transform.Identity, definitions, new HashSet<string>(StringComparer.OrdinalIgnoreCase), result, entity.Layer, token);
        }
        return result;
    }

    private static void Visit(CadEntity entity, Transform transform, Dictionary<string, CadBlock> definitions,
        HashSet<string> active, List<ColumnFootprint> output, string sourceLayer, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (entity.Type.Equals("INSERT", StringComparison.OrdinalIgnoreCase))
        {
            if (entity.BlockName is null || !definitions.TryGetValue(entity.BlockName, out var block))
                throw new ArgumentException($"Missing column block definition: {entity.BlockName}.");
            if (!active.Add(block.Name)) throw new ArgumentException($"Cyclic column block reference: {block.Name}.");
            if (entity.Points.Count == 0) throw new ArgumentException("Column insert has no insertion point.");
            var insert = Transform.ForInsert(entity, block.BasePoint);
            foreach (var child in block.Entities) Visit(child, transform.Compose(insert), definitions, active, output, sourceLayer, token);
            active.Remove(block.Name);
        }
        else if ((entity.Type.Equals("LWPOLYLINE", StringComparison.OrdinalIgnoreCase) || entity.Type.Equals("POLYLINE2D", StringComparison.OrdinalIgnoreCase) || entity.Type.Equals("POLYLINE", StringComparison.OrdinalIgnoreCase)) && entity.IsClosed == true)
        {
            var polygon = entity.VertexBulges?.Any(b => Math.Abs(b) > 1e-9) == true
                ? CadCurveTessellator.TessellateClosedPolygon(entity)
                : entity.Points.Select(p => new Point2(p.X, p.Y)).ToArray();
            if (polygon.Count >= 3)
                output.Add(new(polygon.Select(p => transform.Apply(new Point3(p.X, p.Y, 0))).ToArray(), SourceLayer: sourceLayer));
        }
        else if (entity.Type.Equals("CIRCLE", StringComparison.OrdinalIgnoreCase) && entity.Points.Count > 0 && entity.RadiusMm is > 0 and var radius)
        {
            var sx = Math.Sqrt(transform.A * transform.A + transform.C * transform.C);
            var sy = Math.Sqrt(transform.B * transform.B + transform.D * transform.D);
            var dot = transform.A * transform.B + transform.C * transform.D;
            if (Math.Abs(sx - sy) > 1e-9 * Math.Max(sx, sy) || Math.Abs(dot) > 1e-9 * sx * sy)
                throw new ArgumentException("Non-uniformly transformed column circles are ellipses and cannot be represented.");
            output.Add(new([], transform.Apply(entity.Points[0]), radius * sx, sourceLayer));
        }
    }

    private readonly record struct Transform(double A, double B, double C, double D, double X, double Y)
    {
        public static Transform Identity => new(1, 0, 0, 1, 0, 0);
        public static Transform ForInsert(CadEntity e, Point3? origin)
        {
            var p = e.Points[0]; var sx = e.Scale?.X ?? 1; var sy = e.Scale?.Y ?? 1;
            var angle = (e.RotationDeg ?? 0) * Math.PI / 180;
            if (!double.IsFinite(sx) || !double.IsFinite(sy) || sx == 0 || sy == 0 || !double.IsFinite(angle))
                throw new ArgumentException("Column insert transform must be finite and nonzero.");
            var a = Math.Cos(angle) * sx; var b = -Math.Sin(angle) * sy;
            var c = Math.Sin(angle) * sx; var d = Math.Cos(angle) * sy;
            var x = p.X - a * (origin?.X ?? 0) - b * (origin?.Y ?? 0);
            var y = p.Y - c * (origin?.X ?? 0) - d * (origin?.Y ?? 0);
            if (!double.IsFinite(x) || !double.IsFinite(y)) throw new ArgumentException("Column insert coordinates must be finite.");
            return new(a, b, c, d, x, y);
        }
        public Point2 Apply(Point3 p) => new(A * p.X + B * p.Y + X, C * p.X + D * p.Y + Y);
        public Transform Compose(Transform inner) => new(A * inner.A + B * inner.C, A * inner.B + B * inner.D,
            C * inner.A + D * inner.C, C * inner.B + D * inner.D, A * inner.X + B * inner.Y + X, C * inner.X + D * inner.Y + Y);
    }
}
