using Reviteer.Contracts;

namespace Reviteer.RevitBridge.Features.ModelBuilder;

public sealed partial class RevitGeometrySanitizer
{
    public SanitizedLoopResult SanitizePolygonLoop(
        IReadOnlyList<Point2>? pointsMm,
        double targetElevationFeet = 0.0,
        string? elementLabel = null)
    {
        var label = elementLabel ?? "polygon";
        if (pointsMm is null || pointsMm.Count < 3)
        {
            return new(false, [], 0, GeometrySanitizationFailure.DegenerateLoop,
                $"Skipped {label}: Polygon requires at least 3 vertices.");
        }

        var vertices = new List<SanitizedPoint3Feet>(pointsMm.Count);
        foreach (var pt in pointsMm)
        {
            var sanitized = SanitizePointMm(pt, targetElevationFeet, label);
            if (!sanitized.IsValid)
            {
                return new(false, [], 0, sanitized.Reason, sanitized.Warning);
            }

            vertices.Add(sanitized.Point);
        }

        PruneLoopVertices(vertices);

        if (vertices.Count < 3)
        {
            return new(false, [], 0, GeometrySanitizationFailure.DegenerateLoop,
                $"Skipped {label}: Degenerate polygon (< 3 distinct edges after short/collinear cleanup).");
        }

        var area = ComputeSignedArea2D(vertices);
        var absArea = Math.Abs(area);
        if (HasSelfIntersection(vertices))
        {
            return new(false, [], absArea, GeometrySanitizationFailure.SelfIntersectingLoop,
                $"Skipped {label}: Self-intersecting or overlapping boundary edges.");
        }

        if (absArea <= MinCurveLengthFeet * MinCurveLengthFeet)
        {
            return new(false, [], absArea, GeometrySanitizationFailure.DegenerateLoop,
                $"Skipped {label}: Near-zero polygon area ({absArea:F6} sq ft).");
        }

        return new(true, vertices, absArea, GeometrySanitizationFailure.None, null);
    }

    public SanitizedFloorLoopsResult SanitizeFloorLoops(
        IReadOnlyList<Point2>? outerBoundaryMm,
        IReadOnlyList<IReadOnlyList<Point2>>? innerOpeningsMm = null,
        string? elementLabel = null)
    {
        var label = elementLabel ?? "floor";
        var warnings = new List<string>();
        var outer = SanitizePolygonLoop(outerBoundaryMm, targetElevationFeet: 0.0, label);
        if (!outer.IsValid)
        {
            if (outer.Warning is not null)
            {
                warnings.Add(outer.Warning);
            }

            return new(false, outer, [], warnings);
        }

        if (ComputeSignedArea2D(outer.Vertices.ToList()) < 0)
        {
            outer = outer with { Vertices = outer.Vertices.Reverse().ToArray() };
        }

        if (innerOpeningsMm is null || innerOpeningsMm.Count == 0)
        {
            return new(true, outer, [], warnings);
        }

        var validOpenings = new List<SanitizedLoopResult>();
        for (var i = 0; i < innerOpeningsMm.Count; i++)
        {
            var openingLabel = $"{label} opening #{i + 1}";
            var opening = SanitizePolygonLoop(innerOpeningsMm[i], targetElevationFeet: 0.0, openingLabel);
            if (!opening.IsValid)
            {
                if (opening.Warning is not null)
                {
                    warnings.Add(opening.Warning);
                }

                continue;
            }

            if (opening.AreaSqFeet >= outer.AreaSqFeet)
            {
                warnings.Add($"Skipped {openingLabel}: Inner opening area exceeds outer boundary area.");
                continue;
            }

            if (ComputeSignedArea2D(opening.Vertices.ToList()) > 0)
            {
                opening = opening with { Vertices = opening.Vertices.Reverse().ToArray() };
            }

            validOpenings.Add(opening);
        }

        return new(true, outer, validOpenings, warnings);
    }

    private void PruneLoopVertices(List<SanitizedPoint3Feet> vertices)
    {
        bool changed;
        do
        {
            changed = false;

            for (var i = vertices.Count - 1; i >= 1 && vertices.Count >= 2; i--)
            {
                if (Distance2D(vertices[i - 1], vertices[i]) <= MinCurveLengthFeet)
                {
                    vertices.RemoveAt(i);
                    changed = true;
                }
            }

            while (vertices.Count >= 2 && Distance2D(vertices[^1], vertices[0]) <= MinCurveLengthFeet)
            {
                vertices.RemoveAt(vertices.Count - 1);
                changed = true;
            }

            if (vertices.Count < 3)
            {
                break;
            }

            for (var i = 0; i < vertices.Count; i++)
            {
                var n = vertices.Count;
                var prev = vertices[(i - 1 + n) % n];
                var curr = vertices[i];
                var next = vertices[(i + 1) % n];

                if (IsCollinearRedundant(prev, curr, next))
                {
                    vertices.RemoveAt(i);
                    changed = true;
                    break;
                }
            }
        }
        while (changed && vertices.Count >= 3);
    }

    private static bool IsCollinearRedundant(
        SanitizedPoint3Feet prev,
        SanitizedPoint3Feet curr,
        SanitizedPoint3Feet next)
    {
        var vx = next.X - prev.X;
        var vy = next.Y - prev.Y;
        var span = Hypot(vx, vy);
        if (span <= IntersectionEpsilon)
        {
            return false;
        }

        var ax = curr.X - prev.X;
        var ay = curr.Y - prev.Y;
        var bx = next.X - curr.X;
        var by = next.Y - curr.Y;

        var perpDist = Math.Abs(ax * vy - ay * vx) / span;
        var dotForward = ax * bx + ay * by;
        return perpDist <= CollinearPerpToleranceFeet && dotForward > 0;
    }

    private static bool HasSelfIntersection(List<SanitizedPoint3Feet> vertices)
    {
        var n = vertices.Count;
        for (var i = 0; i < n; i++)
        {
            var a1 = vertices[i];
            var a2 = vertices[(i + 1) % n];

            var next = vertices[(i + 2) % n];
            if (IsEdgeReversal(a1, a2, next))
            {
                return true;
            }

            for (var j = i + 2; j < n; j++)
            {
                if (i == 0 && j == n - 1)
                {
                    continue;
                }

                var b1 = vertices[j];
                var b2 = vertices[(j + 1) % n];
                if (SegmentsIntersect2D(a1, a2, b1, b2))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsEdgeReversal(SanitizedPoint3Feet a, SanitizedPoint3Feet b, SanitizedPoint3Feet c)
    {
        var ux = b.X - a.X;
        var uy = b.Y - a.Y;
        var vx = c.X - b.X;
        var vy = c.Y - b.Y;
        var lu = Hypot(ux, uy);
        var lv = Hypot(vx, vy);
        if (lu <= IntersectionEpsilon || lv <= IntersectionEpsilon)
        {
            return true;
        }

        var cosAngle = (ux * vx + uy * vy) / (lu * lv);
        return cosAngle < -0.999999;
    }

    private static bool SegmentsIntersect2D(
        SanitizedPoint3Feet a1,
        SanitizedPoint3Feet a2,
        SanitizedPoint3Feet b1,
        SanitizedPoint3Feet b2)
    {
        if (Math.Max(a1.X, a2.X) + IntersectionEpsilon < Math.Min(b1.X, b2.X)
            || Math.Max(b1.X, b2.X) + IntersectionEpsilon < Math.Min(a1.X, a2.X)
            || Math.Max(a1.Y, a2.Y) + IntersectionEpsilon < Math.Min(b1.Y, b2.Y)
            || Math.Max(b1.Y, b2.Y) + IntersectionEpsilon < Math.Min(a1.Y, a2.Y))
        {
            return false;
        }

        var d1 = Cross2D(b1, b2, a1);
        var d2 = Cross2D(b1, b2, a2);
        var d3 = Cross2D(a1, a2, b1);
        var d4 = Cross2D(a1, a2, b2);

        if (((d1 > IntersectionEpsilon && d2 < -IntersectionEpsilon) || (d1 < -IntersectionEpsilon && d2 > IntersectionEpsilon))
            && ((d3 > IntersectionEpsilon && d4 < -IntersectionEpsilon) || (d3 < -IntersectionEpsilon && d4 > IntersectionEpsilon)))
        {
            return true;
        }

        return (Math.Abs(d1) <= IntersectionEpsilon && OnBoundingBox(b1, b2, a1))
               || (Math.Abs(d2) <= IntersectionEpsilon && OnBoundingBox(b1, b2, a2))
               || (Math.Abs(d3) <= IntersectionEpsilon && OnBoundingBox(a1, a2, b1))
               || (Math.Abs(d4) <= IntersectionEpsilon && OnBoundingBox(a1, a2, b2));
    }

    private static double Cross2D(SanitizedPoint3Feet o, SanitizedPoint3Feet a, SanitizedPoint3Feet b)
        => (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);

    private static bool OnBoundingBox(SanitizedPoint3Feet p, SanitizedPoint3Feet q, SanitizedPoint3Feet r)
        => r.X <= Math.Max(p.X, q.X) + IntersectionEpsilon
           && r.X >= Math.Min(p.X, q.X) - IntersectionEpsilon
           && r.Y <= Math.Max(p.Y, q.Y) + IntersectionEpsilon
           && r.Y >= Math.Min(p.Y, q.Y) - IntersectionEpsilon;

    private static double ComputeSignedArea2D(List<SanitizedPoint3Feet> vertices)
    {
        var sum = 0.0;
        for (var i = 0; i < vertices.Count; i++)
        {
            var a = vertices[i];
            var b = vertices[(i + 1) % vertices.Count];
            sum += (a.X * b.Y) - (b.X * a.Y);
        }

        return 0.5 * sum;
    }
}
