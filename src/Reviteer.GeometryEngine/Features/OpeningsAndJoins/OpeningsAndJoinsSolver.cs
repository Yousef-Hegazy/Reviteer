using Microsoft.Extensions.DependencyInjection;
using NetTopologySuite.Geometries;
using NetTopologySuite.Index.Strtree;
using Reviteer.Contracts;
using Reviteer.GeometryEngine.Features.WallCenterlines;

namespace Reviteer.GeometryEngine.Features.OpeningsAndJoins;

public sealed record OpeningInsert(string Id, OpeningKind Kind, Point2 Position)
{
    public double? OrientationDeg { get; init; }
    public double? WidthMm { get; init; }
    public string? SourceEntityId { get; init; }
    public IReadOnlyList<string>? SourceEntityIds { get; init; }
    public bool? FlipHand { get; init; }
    public bool? FlipFacing { get; init; }
    public bool IsUncertain { get; init; }
    public string? UncertaintyReason { get; init; }
}
public sealed record JoinedWall(string Id, Point2 Start, Point2 End, double ThicknessMm);
public sealed record HostedOpening(string Id, OpeningKind Kind, string WallId, Point2 Position, double OffsetMm)
{
    public double? WallAngleDeg { get; init; }
    public bool IsAmbiguousHost { get; init; }
    public IReadOnlyList<string>? CandidateWallIds { get; init; }
}
public sealed record JoinResult(IReadOnlyList<JoinedWall> Walls, IReadOnlyList<HostedOpening> Openings, IReadOnlyList<OpeningInsert> UnhostedOpenings);

public static class OpeningsAndJoinsRegistration
{
    public static IServiceCollection AddOpeningsAndJoins(this IServiceCollection services) => services.AddSingleton<OpeningsAndJoinsSolver>();
}

public sealed class OpeningsAndJoinsSolver
{
    private const double MinCutSpacingMm = 1.5;

    public Task<JoinResult> SolveAsync(IReadOnlyList<WallCenterline> centerlines, IReadOnlyList<OpeningInsert> inserts,
        double toleranceMm, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(centerlines);
        ArgumentNullException.ThrowIfNull(inserts);
        if (!double.IsFinite(toleranceMm) || toleranceMm < 0) throw new ArgumentOutOfRangeException(nameof(toleranceMm));
        return Task.Run(() => Solve(centerlines, inserts, toleranceMm, cancellationToken), cancellationToken);
    }

    private static JoinResult Solve(IReadOnlyList<WallCenterline> lines, IReadOnlyList<OpeningInsert> inserts, double tolerance, CancellationToken token)
    {
        var segments = lines.Select(line => Segment.Create(line)).OrderBy(s => s.A.X).ThenBy(s => s.A.Y)
            .ThenBy(s => s.B.X).ThenBy(s => s.B.Y).ThenBy(s => s.Thickness).ToArray();
        var index = new STRtree<int>();
        for (var i = 0; i < segments.Length; i++) index.Insert(Bounds(segments[i].A, segments[i].B, tolerance), i);
        index.Build();
        var cuts = segments.Select(s => new List<Point2> { s.A, s.B }).ToArray();
        for (var i = 0; i < segments.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            foreach (var j in index.Query(Bounds(segments[i].A, segments[i].B, tolerance)).Where(j => j > i).Order())
            {
                token.ThrowIfCancellationRequested();
                Node(segments[i], segments[j], cuts[i], cuts[j], tolerance);
            }
        }
        var pieces = new List<Segment>();
        for (var i = 0; i < segments.Length; i++)
        {
            var s = segments[i];
            var ordered = CollapseCloseCuts(
                cuts[i].Distinct().OrderBy(p => Parameter(s, p)).ThenBy(p => p.X).ThenBy(p => p.Y).ToArray(),
                MinCutSpacingMm);
            for (var k = 1; k < ordered.Count; k++)
                if (Distance(ordered[k - 1], ordered[k]) > 1e-8)
                    pieces.Add(Segment.Create(ordered[k - 1], ordered[k], s.Thickness));
        }
        var walls = pieces.Distinct().OrderBy(s => s.A.X).ThenBy(s => s.A.Y).ThenBy(s => s.B.X)
            .ThenBy(s => s.B.Y).ThenBy(s => s.Thickness)
            .Select((s, i) => new JoinedWall($"wall-{i + 1:D6}", s.A, s.B, s.Thickness)).ToList();
        BridgeOpeningGaps(walls, inserts, tolerance);
        var wallIndex = new STRtree<int>();
        for (var i = 0; i < walls.Count; i++) wallIndex.Insert(Bounds(walls[i].Start, walls[i].End, tolerance), i);
        wallIndex.Build();
        var hosted = new List<HostedOpening>();
        var unhosted = new List<OpeningInsert>();
        var hostedIntervalsByWall = new Dictionary<string, List<(double Start, double End)>>(StringComparer.Ordinal);
        foreach (var insert in inserts.OrderBy(x => x.Id, StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(insert);
            Validate(insert.Position);
            if (string.IsNullOrWhiteSpace(insert.Id)) throw new ArgumentException("Opening IDs are required.", nameof(inserts));
            var openingWidth = insert.WidthMm is > 0 ? insert.WidthMm.Value : 0.0;
            var hasWidth = openingWidth > 0.0;
            var candidates = wallIndex.Query(Bounds(insert.Position, insert.Position, tolerance))
                .Select(i => walls[i]).Select(w => (Wall: w, Point: Project(insert.Position, w.Start, w.End)))
                .Select(x =>
                {
                    var wallLen = Distance(x.Wall.Start, x.Wall.End);
                    var dist = Distance(insert.Position, x.Point);
                    var offset = Distance(x.Wall.Start, x.Point);
                    var wallAngle = Math.Atan2(x.Wall.End.Y - x.Wall.Start.Y, x.Wall.End.X - x.Wall.Start.X) * 180.0 / Math.PI;
                    var angleDiff = insert.OrientationDeg.HasValue ? AxialAngleDiffDeg(wallAngle, insert.OrientationDeg.Value) : 0.0;
                    var canHostWidth = !hasWidth || wallLen >= openingWidth + 1.0;
                    var halfW = openingWidth * 0.5;
                    var overhangMm = hasWidth
                        ? Math.Max(0.0, halfW - offset) + Math.Max(0.0, offset + halfW - wallLen)
                        : 0.0;
                    var overlapsExisting = false;
                    if (hasWidth && canHostWidth && hostedIntervalsByWall.TryGetValue(x.Wall.Id, out var existingIntervals))
                    {
                        var minMargin = Math.Min(30.48, Math.Max(0.0, (wallLen - openingWidth) * 0.49));
                        var minCenter = halfW + minMargin;
                        var maxCenter = wallLen - minCenter;
                        var clampedCenter = Math.Clamp(offset, minCenter, maxCenter);
                        var spanStart = clampedCenter - halfW;
                        var spanEnd = clampedCenter + halfW;
                        overlapsExisting = existingIntervals.Any(iv => Math.Min(spanEnd, iv.End) - Math.Max(spanStart, iv.Start) > 10.0);
                    }
                    return (x.Wall, x.Point, WallLength: wallLen, Offset: offset, Distance: dist, WallAngleDeg: wallAngle, AngleDiffDeg: angleDiff, CanHostWidth: canHostWidth, OverhangMm: overhangMm, OverlapsExisting: overlapsExisting);
                })
                .Where(x => x.Distance <= tolerance && x.CanHostWidth)
                .OrderBy(x => x.OverlapsExisting ? 1 : 0)
                .ThenBy(x => x.AngleDiffDeg > 25.0 ? 1 : 0)
                .ThenBy(x => x.OverhangMm > 10.0 ? 1 : 0)
                .ThenBy(x => x.Distance)
                .ThenBy(x => x.OverhangMm)
                .ThenBy(x => x.AngleDiffDeg)
                .ThenBy(x => x.Wall.Id, StringComparer.Ordinal)
                .ToArray();
            if (candidates.Length == 0) { unhosted.Add(insert); continue; }
            var best = candidates[0];
            if (hasWidth)
            {
                var halfW = openingWidth * 0.5;
                var minMargin = Math.Min(30.48, Math.Max(0.0, (best.WallLength - openingWidth) * 0.49));
                var minCenter = halfW + minMargin;
                var maxCenter = best.WallLength - minCenter;
                var clampedCenter = Math.Clamp(best.Offset, minCenter, maxCenter);
                if (!hostedIntervalsByWall.TryGetValue(best.Wall.Id, out var intervals))
                {
                    intervals = [];
                    hostedIntervalsByWall[best.Wall.Id] = intervals;
                }
                intervals.Add((clampedCenter - halfW, clampedCenter + halfW));
            }
            var closeTies = candidates
                .Where(c => c.Wall.Id != best.Wall.Id && Math.Abs(c.Distance - best.Distance) <= 10.0 && Math.Abs(c.AngleDiffDeg - best.AngleDiffDeg) <= 10.0 && c.OverlapsExisting == best.OverlapsExisting)
                .Select(c => c.Wall.Id)
                .ToArray();
            var isAmbiguous = closeTies.Length > 0;
            hosted.Add(new HostedOpening(insert.Id, insert.Kind, best.Wall.Id, best.Point, best.Offset)
            {
                WallAngleDeg = best.WallAngleDeg,
                IsAmbiguousHost = isAmbiguous,
                CandidateWallIds = isAmbiguous ? new[] { best.Wall.Id }.Concat(closeTies).ToArray() : null
            });
        }
        return new JoinResult(walls, hosted, unhosted);
    }

    private static void Node(Segment a, Segment b, List<Point2> ca, List<Point2> cb, double tolerance)
    {
        var ax = a.B.X - a.A.X; var ay = a.B.Y - a.A.Y;
        var bx = b.B.X - b.A.X; var by = b.B.Y - b.A.Y;
        var cross = ax * by - ay * bx;
        if (Math.Abs(cross) > 1e-12 * Math.Sqrt((ax * ax + ay * ay) * (bx * bx + by * by)))
        {
            var dx = b.A.X - a.A.X; var dy = b.A.Y - a.A.Y;
            var t = (dx * by - dy * bx) / cross; var u = (dx * ay - dy * ax) / cross;
            var point = new Point2(a.A.X + t * ax, a.A.Y + t * ay);
            if (t >= 0 && t <= 1 && u >= 0 && u <= 1) { ca.Add(point); cb.Add(point); return; }
            // Extend only endpoints that are within tolerance of the intersection.
            var lenA = Distance(a.A, a.B); var lenB = Distance(b.A, b.B);
            if (t >= -tolerance / lenA && t <= 1 + tolerance / lenA &&
                u >= -tolerance / lenB && u <= 1 + tolerance / lenB)
            { AddOrReplace(a, ca, point, t); AddOrReplace(b, cb, point, u); return; }
        }
        var p1 = a.A; var p2 = b.A; var best = Distance(a.A, b.A);
        var d = Distance(a.A, b.B); if (d < best) { best = d; p1 = a.A; p2 = b.B; }
        d = Distance(a.B, b.A); if (d < best) { best = d; p1 = a.B; p2 = b.A; }
        d = Distance(a.B, b.B); if (d < best) { best = d; p1 = a.B; p2 = b.B; }
        var pair = (Item1: p1, Item2: p2);
        if (best <= tolerance)
        {
            var midpoint = new Point2((pair.Item1.X + pair.Item2.X) / 2, (pair.Item1.Y + pair.Item2.Y) / 2);
            ca.Remove(pair.Item1); cb.Remove(pair.Item2); ca.Add(midpoint); cb.Add(midpoint);
            return;
        }
        SnapEndpoint(a.A, ca, b, cb, tolerance); SnapEndpoint(a.B, ca, b, cb, tolerance);
        SnapEndpoint(b.A, cb, a, ca, tolerance); SnapEndpoint(b.B, cb, a, ca, tolerance);
    }

    private static void AddOrReplace(Segment s, List<Point2> cuts, Point2 point, double t)
    {
        if (t < 0) cuts.Remove(s.A); else if (t > 1) cuts.Remove(s.B);
        cuts.Add(point);
    }
    private static void SnapEndpoint(Point2 endpoint, List<Point2> source, Segment target, List<Point2> destination, double tolerance)
    {
        var projected = Project(endpoint, target.A, target.B);
        if (Distance(endpoint, projected) > tolerance) return;
        source.Remove(endpoint); source.Add(projected); destination.Add(projected);
    }
    private static Point2 Project(Point2 p, Point2 a, Point2 b)
    {
        var dx = b.X - a.X; var dy = b.Y - a.Y;
        var t = Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / (dx * dx + dy * dy), 0, 1);
        return new Point2(a.X + t * dx, a.Y + t * dy);
    }
    private static List<Point2> CollapseCloseCuts(Point2[] ordered, double minSpacingMm)
    {
        if (ordered.Length <= 2) return [.. ordered];
        var start = ordered[0];
        var end = ordered[^1];
        if (Distance(start, end) <= minSpacingMm) return [start, end];

        var result = new List<Point2>(ordered.Length) { start };
        for (var k = 1; k < ordered.Length - 1; k++)
        {
            var cut = ordered[k];
            if (Distance(result[^1], cut) >= minSpacingMm && Distance(cut, end) >= minSpacingMm)
                result.Add(cut);
        }
        result.Add(end);
        return result;
    }

    private static void BridgeOpeningGaps(List<JoinedWall> walls, IReadOnlyList<OpeningInsert> inserts, double tolerance)
    {
        foreach (var insert in inserts.OrderBy(x => x.Id, StringComparer.Ordinal))
        {
            if (insert.WidthMm is not (> 0 and var width) || !insert.OrientationDeg.HasValue) continue;
            var alreadyHosted = walls.Any(w =>
                Distance(w.Start, w.End) >= width + 1.0 &&
                Distance(insert.Position, Project(insert.Position, w.Start, w.End)) <= tolerance);
            if (alreadyHosted) continue;

            var rad = insert.OrientationDeg.Value * Math.PI / 180.0;
            var ux = Math.Cos(rad);
            var uy = Math.Sin(rad);
            var halfW = width * 0.5;
            var j1 = new Point2(insert.Position.X - halfW * ux, insert.Position.Y - halfW * uy);
            var j2 = new Point2(insert.Position.X + halfW * ux, insert.Position.Y + halfW * uy);

            int FindWallAtJamb(Point2 jamb, int excludeIndex)
            {
                var bestIdx = -1;
                var bestDist = tolerance;
                for (var i = 0; i < walls.Count; i++)
                {
                    if (i == excludeIndex) continue;
                    var w = walls[i];
                    var wAngle = Math.Atan2(w.End.Y - w.Start.Y, w.End.X - w.Start.X) * 180.0 / Math.PI;
                    if (AxialAngleDiffDeg(wAngle, insert.OrientationDeg.Value) > 15.0) continue;
                    var d = Math.Min(Distance(jamb, w.Start), Distance(jamb, w.End));
                    if (d <= bestDist) { bestDist = d; bestIdx = i; }
                }
                return bestIdx;
            }

            var i1 = FindWallAtJamb(j1, -1);
            var i2 = FindWallAtJamb(j2, i1);
            if (i1 >= 0 && i2 >= 0)
            {
                var w1 = walls[i1];
                var w2 = walls[i2];
                var far1 = Distance(j1, w1.Start) > Distance(j1, w1.End) ? w1.Start : w1.End;
                var far2 = Distance(j2, w2.Start) > Distance(j2, w2.End) ? w2.Start : w2.End;
                var merged = new JoinedWall(w1.Id, far1, far2, (w1.ThicknessMm + w2.ThicknessMm) * 0.5);
                walls[i1] = merged;
                walls.RemoveAt(i2);
            }
            else if (i1 >= 0 || i2 >= 0)
            {
                var idx = i1 >= 0 ? i1 : i2;
                var jamb = i1 >= 0 ? j1 : j2;
                var otherJamb = i1 >= 0 ? j2 : j1;
                var w = walls[idx];
                var far = Distance(jamb, w.Start) > Distance(jamb, w.End) ? w.Start : w.End;
                walls[idx] = new JoinedWall(w.Id, far, otherJamb, w.ThicknessMm);
            }
        }
    }

    private static double AxialAngleDiffDeg(double aDeg, double bDeg)
    {
        var diff = Math.Abs((aDeg - bDeg) % 180.0);
        if (diff > 90.0) diff = 180.0 - diff;
        return diff;
    }

    private static double Parameter(Segment s, Point2 p) => (p.X - s.A.X) * (s.B.X - s.A.X) + (p.Y - s.A.Y) * (s.B.Y - s.A.Y);
    private static double Distance(Point2 a, Point2 b) => Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2));
    private static Envelope Bounds(Point2 a, Point2 b, double padding) => new(Math.Min(a.X, b.X) - padding, Math.Max(a.X, b.X) + padding, Math.Min(a.Y, b.Y) - padding, Math.Max(a.Y, b.Y) + padding);
    private static void Validate(Point2 p)
    {
        ArgumentNullException.ThrowIfNull(p);
        if (!double.IsFinite(p.X) || !double.IsFinite(p.Y)) throw new ArgumentException("Coordinates must be finite.");
    }
    private sealed record Segment(Point2 A, Point2 B, double Thickness)
    {
        public static Segment Create(WallCenterline line)
        {
            ArgumentNullException.ThrowIfNull(line);
            return Create(line.Start, line.End, line.ThicknessMm);
        }
        public static Segment Create(Point2 a, Point2 b, double thickness)
        {
            Validate(a); Validate(b);
            if (!double.IsFinite(thickness) || thickness <= 0 || Distance(a, b) <= 1e-8) throw new ArgumentException("Walls must have positive length and thickness.");
            if (a.X > b.X || (a.X == b.X && a.Y > b.Y)) (a, b) = (b, a);
            return new Segment(a, b, thickness);
        }
    }
}
