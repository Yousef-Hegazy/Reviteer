using Reviteer.Contracts;

namespace Reviteer.Enrichment.Features.ComplianceAdvisories;

internal static class ComplianceGeometry
{
    private const double EndpointSnapMm = 50.0;

    public static double SignedAreaMm2(IReadOnlyList<Point2> ring)
    {
        if (ring.Count < 3) return 0;
        double sum = 0;
        for (var i = 0; i < ring.Count; i++)
        {
            var a = ring[i];
            var b = ring[(i + 1) % ring.Count];
            sum += (a.X * b.Y) - (b.X * a.Y);
        }
        return sum / 2.0;
    }

    public static double PolygonAreaM2(IReadOnlyList<Point2> ring) => Math.Abs(SignedAreaMm2(ring)) / 1_000_000.0;

    public static Point2 Centroid(IReadOnlyList<Point2> ring)
    {
        if (ring.Count == 0) return new Point2(0, 0);
        var avgX = ring.Average(p => p.X);
        var avgY = ring.Average(p => p.Y);
        return new Point2(avgX, avgY);
    }

    public static bool PointInPolygon(Point2 point, IReadOnlyList<Point2> polygon)
    {
        if (polygon.Count < 3) return false;
        var inside = false;
        for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
        {
            var pi = polygon[i];
            var pj = polygon[j];
            if ((pi.Y > point.Y) != (pj.Y > point.Y)
                && point.X < (pj.X - pi.X) * (point.Y - pi.Y) / (pj.Y - pi.Y) + pi.X)
            {
                inside = !inside;
            }
        }
        return inside;
    }

    public static double DistanceMm(Point2 a, Point2 b) => Hypot(b.X - a.X, b.Y - a.Y);

    public static double PointToSegmentDistanceMm(Point2 p, Point2 a, Point2 b)
    {
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        var lenSq = (dx * dx) + (dy * dy);
        if (lenSq <= 1e-9) return DistanceMm(p, a);
        var t = Math.Clamp((((p.X - a.X) * dx) + ((p.Y - a.Y) * dy)) / lenSq, 0.0, 1.0);
        return Hypot(p.X - (a.X + (t * dx)), p.Y - (a.Y + (t * dy)));
    }

    public static double SegmentToSegmentDistanceMm(Point2 a1, Point2 a2, Point2 b1, Point2 b2)
    {
        if (SegmentsIntersect(a1, a2, b1, b2)) return 0;
        return Math.Min(
            Math.Min(PointToSegmentDistanceMm(a1, b1, b2), PointToSegmentDistanceMm(a2, b1, b2)),
            Math.Min(PointToSegmentDistanceMm(b1, a1, a2), PointToSegmentDistanceMm(b2, a1, a2)));
    }

    public static IReadOnlyList<Point2>? TryExtractClosedBoundaryLoop(IReadOnlyList<WallElement> boundaryWalls)
    {
        if (boundaryWalls.Count < 3) return null;

        var remaining = boundaryWalls.ToList();
        var loop = new List<Point2> { remaining[0].Start, remaining[0].End };
        remaining.RemoveAt(0);

        while (remaining.Count > 0)
        {
            var tail = loop[^1];
            var matchIndex = -1;
            var reverse = false;
            var bestDistance = double.MaxValue;

            for (var i = 0; i < remaining.Count; i++)
            {
                var dStart = DistanceMm(tail, remaining[i].Start);
                if (dStart < bestDistance && dStart <= EndpointSnapMm)
                {
                    bestDistance = dStart;
                    matchIndex = i;
                    reverse = false;
                }

                var dEnd = DistanceMm(tail, remaining[i].End);
                if (dEnd < bestDistance && dEnd <= EndpointSnapMm)
                {
                    bestDistance = dEnd;
                    matchIndex = i;
                    reverse = true;
                }
            }

            if (matchIndex < 0) return null;
            var nextWall = remaining[matchIndex];
            remaining.RemoveAt(matchIndex);
            var nextPoint = reverse ? nextWall.Start : nextWall.End;
            if (DistanceMm(nextPoint, loop[0]) <= EndpointSnapMm)
            {
                return loop.Count >= 3 ? loop : null;
            }
            loop.Add(nextPoint);
        }

        return DistanceMm(loop[^1], loop[0]) <= EndpointSnapMm && loop.Count >= 3
            ? loop
            : null;
    }

    public static bool IsSouthOrWestFacing(WallElement wall, Point2? footprintCentroid, double trueNorthAngleDeg)
    {
        var dx = wall.End.X - wall.Start.X;
        var dy = wall.End.Y - wall.Start.Y;
        var length = Hypot(dx, dy);
        if (length <= 1e-6) return false;

        var tx = dx / length;
        var ty = dy / length;
        // Default outward normal assumes CCW exterior loop: (ty, -tx).
        var nx = ty;
        var ny = -tx;

        if (footprintCentroid is { } centroid)
        {
            var midX = (wall.Start.X + wall.End.X) / 2.0;
            var midY = (wall.Start.Y + wall.End.Y) / 2.0;
            var toOutX = midX - centroid.X;
            var toOutY = midY - centroid.Y;
            if ((nx * toOutX) + (ny * toOutY) < 0)
            {
                nx = -nx;
                ny = -ny;
            }
        }

        var rawAzimuthDeg = Math.Atan2(nx, ny) * (180.0 / Math.PI);
        var trueAzimuthDeg = NormalizeDegrees(rawAzimuthDeg - trueNorthAngleDeg);
        return trueAzimuthDeg is >= 135.0 and <= 315.0;
    }

    public static bool IsFrontEdge(Point2 edgeStart, Point2 edgeEnd, Point2 siteCentroid, StreetOrientation orientation)
    {
        var dx = edgeEnd.X - edgeStart.X;
        var dy = edgeEnd.Y - edgeStart.Y;
        var len = Hypot(dx, dy);
        if (len <= 1e-6) return false;

        var nx = dy / len;
        var ny = -dx / len;
        var midX = (edgeStart.X + edgeEnd.X) / 2.0;
        var midY = (edgeStart.Y + edgeEnd.Y) / 2.0;
        if ((nx * (midX - siteCentroid.X)) + (ny * (midY - siteCentroid.Y)) < 0)
        {
            nx = -nx;
            ny = -ny;
        }

        return orientation switch
        {
            StreetOrientation.South => ny <= -0.5,
            StreetOrientation.North => ny >= 0.5,
            StreetOrientation.East => nx >= 0.5,
            StreetOrientation.West => nx <= -0.5,
            _ => false
        };
    }

    private static double Hypot(double x, double y) => Math.Sqrt((x * x) + (y * y));

    private static double NormalizeDegrees(double deg)
    {
        var normalized = deg % 360.0;
        return normalized < 0 ? normalized + 360.0 : normalized;
    }

    private static bool SegmentsIntersect(Point2 p1, Point2 p2, Point2 q1, Point2 q2)
    {
        var o1 = Orientation(p1, p2, q1);
        var o2 = Orientation(p1, p2, q2);
        var o3 = Orientation(q1, q2, p1);
        var o4 = Orientation(q1, q2, p2);
        return (o1 * o2 < 0) && (o3 * o4 < 0);
    }

    private static int Orientation(Point2 a, Point2 b, Point2 c)
    {
        var val = ((b.Y - a.Y) * (c.X - b.X)) - ((b.X - a.X) * (c.Y - b.Y));
        if (Math.Abs(val) <= 1e-9) return 0;
        return val > 0 ? 1 : -1;
    }
}
