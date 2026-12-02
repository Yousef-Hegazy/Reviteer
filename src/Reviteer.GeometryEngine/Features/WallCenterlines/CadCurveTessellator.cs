using Reviteer.Contracts;

namespace Reviteer.GeometryEngine.Features.WallCenterlines;

/// <summary>
/// Deterministic tessellator for CAD ARC, CIRCLE, and bulged polyline segments.
/// </summary>
public static class CadCurveTessellator
{
    public static IReadOnlyList<(Point2 Start, Point2 End)> ExtractSegments(CadEntity entity, double maxChordErrorMm = 5.0)
    {
        ArgumentNullException.ThrowIfNull(entity);

        if (entity.Type.Equals("ARC", StringComparison.OrdinalIgnoreCase))
        {
            if (entity.Points.Count == 0 || entity.RadiusMm is not (> 0 and var radius) ||
                entity.StartAngleDeg is not double startDeg || entity.EndAngleDeg is not double endDeg)
            {
                return [];
            }

            var center = new Point2(entity.Points[0].X, entity.Points[0].Y);
            var pts = TessellateArc(center, radius, startDeg, endDeg, maxChordErrorMm);
            return ToSegments(pts);
        }

        if (entity.Type.Equals("CIRCLE", StringComparison.OrdinalIgnoreCase))
        {
            if (entity.Points.Count == 0 || entity.RadiusMm is not (> 0 and var radius))
            {
                return [];
            }

            var center = new Point2(entity.Points[0].X, entity.Points[0].Y);
            var pts = TessellateArc(center, radius, 0, 360, maxChordErrorMm, minSegments: 8, maxSegments: 64);
            return ToSegments(pts);
        }

        if (!entity.Type.Equals("LINE", StringComparison.OrdinalIgnoreCase) &&
            !entity.Type.Equals("LWPOLYLINE", StringComparison.OrdinalIgnoreCase) &&
            !entity.Type.Equals("POLYLINE2D", StringComparison.OrdinalIgnoreCase) &&
            !entity.Type.Equals("POLYLINE3D", StringComparison.OrdinalIgnoreCase) &&
            !entity.Type.Equals("POLYLINE", StringComparison.OrdinalIgnoreCase))
        {
            return [];
        }

        if (entity.Points.Count < 2)
        {
            return [];
        }

        var result = new List<(Point2 Start, Point2 End)>();
        for (var i = 1; i < entity.Points.Count; i++)
        {
            var p0 = new Point2(entity.Points[i - 1].X, entity.Points[i - 1].Y);
            var p1 = new Point2(entity.Points[i].X, entity.Points[i].Y);
            var bulge = entity.VertexBulges is not null && i - 1 < entity.VertexBulges.Count ? entity.VertexBulges[i - 1] : 0.0;
            AddBulgeSegments(p0, p1, bulge, maxChordErrorMm, result);
        }

        if (entity.IsClosed == true && entity.Points.Count > 2)
        {
            var p0 = new Point2(entity.Points[^1].X, entity.Points[^1].Y);
            var p1 = new Point2(entity.Points[0].X, entity.Points[0].Y);
            var bulge = entity.VertexBulges is not null && entity.Points.Count - 1 < entity.VertexBulges.Count
                ? entity.VertexBulges[entity.Points.Count - 1]
                : 0.0;
            AddBulgeSegments(p0, p1, bulge, maxChordErrorMm, result);
        }

        return result;
    }

    public static IReadOnlyList<Point2> TessellateClosedPolygon(CadEntity entity, double maxChordErrorMm = 5.0)
    {
        var segments = ExtractSegments(entity, maxChordErrorMm);
        if (segments.Count == 0)
        {
            return [];
        }

        var pts = new List<Point2>(segments.Count) { segments[0].Start };
        for (var i = 0; i < segments.Count - 1; i++)
        {
            pts.Add(segments[i].End);
        }

        return pts;
    }

    public static IReadOnlyList<Point2> TessellateArc(
        Point2 center,
        double radiusMm,
        double startAngleDeg,
        double endAngleDeg,
        double maxChordErrorMm = 5.0,
        int minSegments = 4,
        int maxSegments = 64)
    {
        if (!double.IsFinite(radiusMm) || radiusMm <= 0 || !double.IsFinite(startAngleDeg) || !double.IsFinite(endAngleDeg))
        {
            return [];
        }

        var sweepDeg = endAngleDeg - startAngleDeg;
        while (sweepDeg <= 0) sweepDeg += 360.0;
        if (sweepDeg > 360.0) sweepDeg %= 360.0;
        if (sweepDeg <= 1e-6) sweepDeg = 360.0;

        var count = ComputeSegmentCount(radiusMm, sweepDeg * Math.PI / 180.0, maxChordErrorMm, minSegments, maxSegments);
        var pts = new Point2[count + 1];
        var startRad = startAngleDeg * Math.PI / 180.0;
        var sweepRad = sweepDeg * Math.PI / 180.0;
        for (var i = 0; i <= count; i++)
        {
            var angle = startRad + sweepRad * i / count;
            pts[i] = new Point2(center.X + radiusMm * Math.Cos(angle), center.Y + radiusMm * Math.Sin(angle));
        }

        return pts;
    }

    public static IReadOnlyList<Point2> TessellateBulgeSegment(
        Point2 p0,
        Point2 p1,
        double bulge,
        double maxChordErrorMm = 5.0,
        int minSegments = 2,
        int maxSegments = 64)
    {
        var dx = p1.X - p0.X;
        var dy = p1.Y - p0.Y;
        var chord = Math.Sqrt(dx * dx + dy * dy);
        if (!double.IsFinite(bulge) || Math.Abs(bulge) <= 1e-9 || chord <= 1e-9)
        {
            return [p0, p1];
        }

        var theta = 4.0 * Math.Atan(bulge);
        var halfTheta = Math.Abs(theta) / 2.0;
        var sinHalf = Math.Sin(halfTheta);
        if (sinHalf <= 1e-9)
        {
            return [p0, p1];
        }

        var radius = chord / (2.0 * sinHalf);
        var mx = (p0.X + p1.X) * 0.5;
        var my = (p0.Y + p1.Y) * 0.5;
        var nx = -dy / chord;
        var ny = dx / chord;
        var offset = (chord * 0.5) * (1.0 - bulge * bulge) / (2.0 * bulge);
        var cx = mx + offset * nx;
        var cy = my + offset * ny;

        var startAngle = Math.Atan2(p0.Y - cy, p0.X - cx);
        var count = ComputeSegmentCount(radius, Math.Abs(theta), maxChordErrorMm, minSegments, maxSegments);
        var pts = new Point2[count + 1];
        pts[0] = p0;
        for (var i = 1; i < count; i++)
        {
            var angle = startAngle + theta * i / count;
            pts[i] = new Point2(cx + radius * Math.Cos(angle), cy + radius * Math.Sin(angle));
        }

        pts[count] = p1;
        return pts;
    }

    private static int ComputeSegmentCount(double radiusMm, double sweepRad, double maxChordErrorMm, int minSegments, int maxSegments)
    {
        var safeErr = Math.Max(maxChordErrorMm, 0.5);
        var cosHalf = Math.Clamp(1.0 - safeErr / Math.Max(radiusMm, safeErr + 1.0), -1.0, 1.0);
        var maxAngleFromErr = 2.0 * Math.Acos(cosHalf);
        var stepRad = Math.Min(maxAngleFromErr, 15.0 * Math.PI / 180.0);
        var scaledMin = Math.Max(minSegments, (int)Math.Ceiling(sweepRad / (45.0 * Math.PI / 180.0)));
        return Math.Clamp((int)Math.Ceiling(sweepRad / Math.Max(stepRad, 1e-4)), scaledMin, maxSegments);
    }

    private static void AddBulgeSegments(Point2 p0, Point2 p1, double bulge, double maxChordErrorMm, List<(Point2 Start, Point2 End)> output)
    {
        var pts = TessellateBulgeSegment(p0, p1, bulge, maxChordErrorMm);
        for (var i = 1; i < pts.Count; i++)
        {
            if (Math.Abs(pts[i].X - pts[i - 1].X) > 1e-9 || Math.Abs(pts[i].Y - pts[i - 1].Y) > 1e-9)
            {
                output.Add((pts[i - 1], pts[i]));
            }
        }
    }

    private static (Point2 Start, Point2 End)[] ToSegments(IReadOnlyList<Point2> pts)
    {
        if (pts.Count < 2) return [];
        var segs = new List<(Point2 Start, Point2 End)>(pts.Count - 1);
        for (var i = 1; i < pts.Count; i++)
        {
            if (Math.Abs(pts[i].X - pts[i - 1].X) > 1e-9 || Math.Abs(pts[i].Y - pts[i - 1].Y) > 1e-9)
            {
                segs.Add((pts[i - 1], pts[i]));
            }
        }
        return [.. segs];
    }
}
