using Reviteer.Contracts;

namespace Reviteer.GeometryEngine.Features.SingleFloorModel;

internal static class ColumnDetector
{
    public static IReadOnlyList<ColumnElement> Detect(IReadOnlyList<ColumnFootprint> footprints, string levelId, double height, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(footprints);
        var columns = new List<ColumnElement>();
        foreach (var footprint in footprints)
        {
            token.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(footprint);
            if (footprint.Center is not null && footprint.RadiusMm is > 0 and var radius && double.IsFinite(radius))
            {
                BoundaryPolygonizer.Validate(footprint.Center);
                columns.Add(new("", levelId, footprint.Center, ColumnShape.Circular, 2 * radius, 2 * radius, height) { SourceLayer = footprint.SourceLayer });
                continue;
            }
            var points = footprint.Boundary.ToArray();
            if (points.Length == 5 && points[0] == points[^1]) points = points[..^1];
            if (points.Length != 4) continue;
            foreach (var point in points) BoundaryPolygonizer.Validate(point);
            var dx = points[1].X - points[0].X; var dy = points[1].Y - points[0].Y;
            var ex = points[2].X - points[1].X; var ey = points[2].Y - points[1].Y;
            var width = Math.Sqrt(dx * dx + dy * dy); var depth = Math.Sqrt(ex * ex + ey * ey);
            if (width <= 0 || depth <= 0 || Math.Abs(dx * ex + dy * ey) > width * depth * 1e-6 ||
                Math.Abs(points[0].X + points[2].X - points[1].X - points[3].X) > 1e-6 ||
                Math.Abs(points[0].Y + points[2].Y - points[1].Y - points[3].Y) > 1e-6) continue;
            var angle = Math.Atan2(dy, dx) * 180 / Math.PI;
            if (width < depth) { (width, depth) = (depth, width); angle += 90; }
            angle = (angle % 180 + 180) % 180;
            if (Math.Abs(width - depth) <= 1e-6) angle %= 90;
            columns.Add(new("", levelId, new((points[0].X + points[2].X) / 2, (points[0].Y + points[2].Y) / 2),
                ColumnShape.Rectangular, width, depth, height, angle)
            { SourceLayer = footprint.SourceLayer });
        }
        return columns.Select(c => c with
        {
            Position = new(Math.Round(c.Position.X, 6), Math.Round(c.Position.Y, 6)),
            WidthMm = Math.Round(c.WidthMm, 6),
            DepthMm = Math.Round(c.DepthMm, 6),
            RotationDeg = Math.Round(c.RotationDeg, 6) % (Math.Abs(c.WidthMm - c.DepthMm) <= 1e-6 ? 90 : 180)
        }).Distinct().OrderBy(c => c.Position.X).ThenBy(c => c.Position.Y).ThenBy(c => c.Shape)
            .ThenBy(c => c.WidthMm).ThenBy(c => c.DepthMm).ThenBy(c => c.RotationDeg)
            .Select((c, i) => c with { Id = $"column-{i + 1:D6}" }).ToArray();
    }
}
