using System.Globalization;
using System.Text.RegularExpressions;
using Reviteer.Contracts;
using Reviteer.GeometryEngine.Features.WallCenterlines;

namespace Reviteer.GeometryEngine.Features.OpeningsAndJoins;

public sealed record ExtractedOpeningCandidate(
    OpeningInsert Insert,
    double MeasuredWidthMm,
    bool WidthIsDefault,
    double? EvidencedHeightMm,
    double? EvidencedSillMm,
    string? FamilyName,
    string EvidenceKind);

public sealed record OpeningExtractionResult(
    IReadOnlyList<ExtractedOpeningCandidate> Candidates,
    IReadOnlyList<string> ConsumedEntityIds,
    IReadOnlyList<string> Warnings);

public static partial class CadOpeningExtractor
{
    private const double MinOpeningWidthMm = 300.0;
    private const double MaxOpeningWidthMm = 5000.0;
    private const double MinJambLengthMm = 80.0;
    private const double MaxJambLengthMm = 450.0;

    public static OpeningExtractionResult Extract(
        IReadOnlyList<CadEntity> entities,
        IReadOnlyList<CadBlock> blocks,
        Func<CadEntity, string> categorySelector,
        int sliceIndex,
        double defaultDoorWidthMm,
        double defaultWindowWidthMm)
    {
        ArgumentNullException.ThrowIfNull(entities);
        ArgumentNullException.ThrowIfNull(blocks);
        ArgumentNullException.ThrowIfNull(categorySelector);

        var blockMap = blocks.GroupBy(b => b.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var openingEntities = entities
            .Where(e => categorySelector(e) is "Doors" or "Windows")
            .OrderBy(e => e.Id, StringComparer.Ordinal)
            .ToArray();

        var candidates = new List<ExtractedOpeningCandidate>();
        var consumed = new HashSet<string>(StringComparer.Ordinal);
        var warnings = new List<string>();
        var seq = 0;

        string NextId() => $"opening-{sliceIndex + 1:D2}-{++seq:D6}";

        // 1. Block INSERTs + ATTRIBs
        foreach (var entity in openingEntities.Where(e => e.Type.Equals("INSERT", StringComparison.OrdinalIgnoreCase) && e.Points.Count > 0))
        {
            consumed.Add(entity.Id);
            var kind = categorySelector(entity) == "Doors" ? OpeningKind.Door : OpeningKind.Window;
            var candidate = ExtractFromInsert(NextId(), kind, entity, blockMap, kind == OpeningKind.Door ? defaultDoorWidthMm : defaultWindowWidthMm);
            candidates.Add(candidate);
            if (candidate.WidthIsDefault)
                warnings.Add($"Opening {candidate.Insert.Id} (source {entity.Id}): width defaulted to {candidate.MeasuredWidthMm:0} mm (not established by block/attributes).");
            if (candidate.Insert.IsUncertain && candidate.Insert.UncertaintyReason is not null)
                warnings.Add($"Uncertain opening {candidate.Insert.Id} (source {entity.Id}): {candidate.Insert.UncertaintyReason}");
        }

        // 2. Door ARC + leaf LINE linework
        var doorArcs = openingEntities.Where(e => !consumed.Contains(e.Id) && categorySelector(e) == "Doors" && e.Type.Equals("ARC", StringComparison.OrdinalIgnoreCase) && e.Points.Count > 0 && e.RadiusMm is >= 350 and <= 2500).ToArray();
        var doorLines = openingEntities.Where(e => !consumed.Contains(e.Id) && categorySelector(e) == "Doors" && e.Type.Equals("LINE", StringComparison.OrdinalIgnoreCase) && e.Points.Count >= 2).ToArray();

        foreach (var arc in doorArcs)
        {
            if (consumed.Contains(arc.Id)) continue;
            var sweep = NormalizeSweepDeg(arc.StartAngleDeg ?? 0, arc.EndAngleDeg ?? 0);
            if (sweep < 55 || sweep > 205) continue;

            var center = new Point2(arc.Points[0].X, arc.Points[0].Y);
            var radius = arc.RadiusMm!.Value;
            var pStart = ArcPoint(center, radius, arc.StartAngleDeg ?? 0);
            var pEnd = ArcPoint(center, radius, arc.EndAngleDeg ?? 0);

            var leaf = doorLines
                .Where(l => !consumed.Contains(l.Id))
                .Select(l => (Line: l, Len: Dist(P2(l.Points[0]), P2(l.Points[1]))))
                .Where(x => Math.Abs(x.Len - radius) <= Math.Max(60.0, radius * 0.15))
                .FirstOrDefault(x => Dist(P2(x.Line.Points[0]), center) <= 60.0 || Dist(P2(x.Line.Points[1]), center) <= 60.0);

            if (leaf.Line is null) continue;

            var leafFar = Dist(P2(leaf.Line.Points[0]), center) <= 60.0 ? P2(leaf.Line.Points[1]) : P2(leaf.Line.Points[0]);
            var strike = Dist(leafFar, pStart) < Dist(leafFar, pEnd) ? pEnd : pStart;
            var mid = new Point2((center.X + strike.X) * 0.5, (center.Y + strike.Y) * 0.5);
            var angleDeg = Math.Atan2(strike.Y - center.Y, strike.X - center.X) * 180.0 / Math.PI;
            var cross = (strike.X - center.X) * (leafFar.Y - center.Y) - (strike.Y - center.Y) * (leafFar.X - center.X);

            consumed.Add(arc.Id);
            consumed.Add(leaf.Line.Id);
            var srcIds = new[] { arc.Id, leaf.Line.Id };
            var insert = new OpeningInsert(NextId(), OpeningKind.Door, mid)
            {
                OrientationDeg = angleDeg,
                WidthMm = Math.Round(radius, 1),
                SourceEntityId = arc.Id,
                SourceEntityIds = srcIds,
                FlipHand = strike.X < center.X,
                FlipFacing = cross < 0
            };
            candidates.Add(new ExtractedOpeningCandidate(insert, Math.Round(radius, 1), false, null, null, null, "DoorArcAndLeaf"));
        }

        // 3. Closed frame/glazing rectangles (e.g. 200mm x width windows on Layer 4)
        foreach (var poly in openingEntities.Where(e => !consumed.Contains(e.Id) && e.IsClosed == true && e.Points.Count >= 4 &&
            (e.Type.Equals("LWPOLYLINE", StringComparison.OrdinalIgnoreCase) || e.Type.Equals("POLYLINE2D", StringComparison.OrdinalIgnoreCase) || e.Type.Equals("POLYLINE", StringComparison.OrdinalIgnoreCase))))
        {
            if (TryExtractRectangleOpening(poly, out var center, out var width, out var angleDeg))
            {
                consumed.Add(poly.Id);
                var kind = categorySelector(poly) == "Doors" ? OpeningKind.Door : OpeningKind.Window;
                var insert = new OpeningInsert(NextId(), kind, center)
                {
                    OrientationDeg = angleDeg,
                    WidthMm = Math.Round(width, 1),
                    SourceEntityId = poly.Id,
                    SourceEntityIds = [poly.Id]
                };
                candidates.Add(new ExtractedOpeningCandidate(insert, Math.Round(width, 1), false, null, null, null, "ClosedFrameRectangle"));
            }
        }

        // 4. Parallel jamb LINE pairs (both Doors and Windows)
        var jambs = openingEntities
            .Where(e => !consumed.Contains(e.Id) && e.Type.Equals("LINE", StringComparison.OrdinalIgnoreCase) && e.Points.Count >= 2)
            .Select(e =>
            {
                var a = P2(e.Points[0]);
                var b = P2(e.Points[1]);
                var len = Dist(a, b);
                return (Entity: e, Cat: categorySelector(e), Mid: new Point2((a.X + b.X) * 0.5, (a.Y + b.Y) * 0.5), Len: len, AngleDeg: Math.Atan2(b.Y - a.Y, b.X - a.X) * 180.0 / Math.PI);
            })
            .Where(x => x.Len >= MinJambLengthMm && x.Len <= MaxJambLengthMm)
            .OrderBy(x => x.Mid.Y).ThenBy(x => x.Mid.X).ThenBy(x => x.Entity.Id, StringComparer.Ordinal)
            .ToArray();

        var pairs = new List<(int I, int J, double Width)>();
        var jambGrid = BuildGrid(jambs.Select(x => x.Mid).ToArray(), MaxOpeningWidthMm);
        for (var i = 0; i < jambs.Length; i++)
        {
            foreach (var j in Neighbours(jambGrid, jambs[i].Mid, MaxOpeningWidthMm, i))
            {
                if (jambs[i].Cat != jambs[j].Cat) continue;
                if (AxialAngleDiffDeg(jambs[i].AngleDeg, jambs[j].AngleDeg) > 10.0) continue;
                var dist = Dist(jambs[i].Mid, jambs[j].Mid);
                if (dist < MinOpeningWidthMm || dist > MaxOpeningWidthMm) continue;
                var spanAngle = Math.Atan2(jambs[j].Mid.Y - jambs[i].Mid.Y, jambs[j].Mid.X - jambs[i].Mid.X) * 180.0 / Math.PI;
                if (Math.Abs(AxialAngleDiffDeg(jambs[i].AngleDeg, spanAngle) - 90.0) > 15.0) continue;
                pairs.Add((i, j, dist));
            }
        }

        foreach (var pair in pairs.OrderBy(p => p.Width).ThenBy(p => jambs[p.I].Entity.Id, StringComparer.Ordinal))
        {
            var a = jambs[pair.I];
            var b = jambs[pair.J];
            if (consumed.Contains(a.Entity.Id) || consumed.Contains(b.Entity.Id)) continue;

            consumed.Add(a.Entity.Id);
            consumed.Add(b.Entity.Id);
            var mid = new Point2((a.Mid.X + b.Mid.X) * 0.5, (a.Mid.Y + b.Mid.Y) * 0.5);
            var spanAngle = Math.Atan2(b.Mid.Y - a.Mid.Y, b.Mid.X - a.Mid.X) * 180.0 / Math.PI;
            var kind = a.Cat == "Doors" ? OpeningKind.Door : OpeningKind.Window;
            var srcIds = new[] { a.Entity.Id, b.Entity.Id };
            var insert = new OpeningInsert(NextId(), kind, mid)
            {
                OrientationDeg = spanAngle,
                WidthMm = Math.Round(pair.Width, 1),
                SourceEntityId = a.Entity.Id,
                SourceEntityIds = srcIds
            };
            candidates.Add(new ExtractedOpeningCandidate(insert, Math.Round(pair.Width, 1), false, null, null, null, "ParallelJambPair"));
        }

        // 5. Window parallel-line symbols (remaining long lines on Windows layers)
        var winLines = openingEntities
            .Where(e => !consumed.Contains(e.Id) && categorySelector(e) == "Windows" && e.Type.Equals("LINE", StringComparison.OrdinalIgnoreCase) && e.Points.Count >= 2)
            .Select(e => (Entity: e, A: P2(e.Points[0]), B: P2(e.Points[1]), Len: Dist(P2(e.Points[0]), P2(e.Points[1])), AngleDeg: Math.Atan2(e.Points[1].Y - e.Points[0].Y, e.Points[1].X - e.Points[0].X) * 180.0 / Math.PI))
            .Where(x => x.Len >= MinOpeningWidthMm && x.Len <= MaxOpeningWidthMm)
            .OrderBy(x => x.Entity.Id, StringComparer.Ordinal)
            .ToArray();

        const double winGroupRadiusMm = 300.0;
        var winGrid = BuildGrid(winLines.Select(x => new Point2((x.A.X + x.B.X) * 0.5, (x.A.Y + x.B.Y) * 0.5)).ToArray(), winGroupRadiusMm);
        for (var i = 0; i < winLines.Length; i++)
        {
            if (consumed.Contains(winLines[i].Entity.Id)) continue;
            var group = new List<int> { i };
            var winMid = new Point2((winLines[i].A.X + winLines[i].B.X) * 0.5, (winLines[i].A.Y + winLines[i].B.Y) * 0.5);
            foreach (var j in Neighbours(winGrid, winMid, winGroupRadiusMm, i))
            {
                if (consumed.Contains(winLines[j].Entity.Id)) continue;
                if (AxialAngleDiffDeg(winLines[i].AngleDeg, winLines[j].AngleDeg) > 5.0) continue;
                if (Math.Abs(winLines[i].Len - winLines[j].Len) > 50.0) continue;
                var midI = new Point2((winLines[i].A.X + winLines[i].B.X) * 0.5, (winLines[i].A.Y + winLines[i].B.Y) * 0.5);
                var midJ = new Point2((winLines[j].A.X + winLines[j].B.X) * 0.5, (winLines[j].A.Y + winLines[j].B.Y) * 0.5);
                if (Dist(midI, midJ) <= winGroupRadiusMm) group.Add(j);
            }

            if (group.Count >= 2)
            {
                var srcIds = new List<string>(group.Count);
                double sx = 0, sy = 0, avgLen = 0;
                foreach (var idx in group)
                {
                    consumed.Add(winLines[idx].Entity.Id);
                    srcIds.Add(winLines[idx].Entity.Id);
                    sx += (winLines[idx].A.X + winLines[idx].B.X) * 0.5;
                    sy += (winLines[idx].A.Y + winLines[idx].B.Y) * 0.5;
                    avgLen += winLines[idx].Len;
                }
                var center = new Point2(sx / group.Count, sy / group.Count);
                var width = Math.Round(avgLen / group.Count, 1);
                var insert = new OpeningInsert(NextId(), OpeningKind.Window, center)
                {
                    OrientationDeg = winLines[i].AngleDeg,
                    WidthMm = width,
                    SourceEntityId = srcIds[0],
                    SourceEntityIds = srcIds
                };
                candidates.Add(new ExtractedOpeningCandidate(insert, width, false, null, null, null, "WindowParallelLines"));
            }
        }

        return new OpeningExtractionResult(candidates, [.. consumed], warnings);
    }

    private static ExtractedOpeningCandidate ExtractFromInsert(
        string id,
        OpeningKind kind,
        CadEntity entity,
        Dictionary<string, CadBlock> blockMap,
        double defaultWidthMm)
    {
        double? attrWidth = null, attrHeight = null, attrSill = null;
        string? familyName = null;

        if (entity.Attributes is not null)
        {
            foreach (var attr in entity.Attributes)
            {
                var tag = attr.Tag.Trim().ToUpperInvariant();
                var val = attr.Value?.Trim() ?? string.Empty;
                if (string.IsNullOrEmpty(val)) continue;

                if (tag is "FAMILY" or "TYPE" or "MARK_TYPE")
                    familyName ??= val;
                else if (tag is "WIDTH" or "W" or "DOOR_WIDTH" or "WINDOW_WIDTH")
                    attrWidth ??= ParseLengthMm(val);
                else if (tag is "HEIGHT" or "H" or "HEAD" or "DOOR_HEIGHT" or "WINDOW_HEIGHT")
                    attrHeight ??= ParseLengthMm(val);
                else if (tag is "SILL" or "SILL_HEIGHT" or "SH")
                    attrSill ??= ParseLengthMm(val);
                else if (TryParseWxH(val, out var w, out var h))
                {
                    attrWidth ??= w;
                    attrHeight ??= h;
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(entity.Text) && TryParseWxH(entity.Text, out var tw, out var th))
        {
            attrWidth ??= tw;
            attrHeight ??= th;
        }

        double? blockWidth = null;
        bool uncertain = false;
        string? uncertaintyReason = null;
        var sx = entity.Scale?.X ?? 1.0;
        var sy = entity.Scale?.Y ?? 1.0;
        var flipHand = sx < 0;
        var flipFacing = sy < 0;

        if (entity.BlockName is not null && !blockMap.TryGetValue(entity.BlockName, out var block))
        {
            uncertain = true;
            uncertaintyReason = $"Missing block definition '{entity.BlockName}'.";
        }
        else if (entity.BlockName is not null && blockMap.TryGetValue(entity.BlockName, out block) && attrWidth is null)
        {
            var arcs = block.Entities.Where(be => be.Type.Equals("ARC", StringComparison.OrdinalIgnoreCase) && be.RadiusMm is > 0).ToArray();
            if (arcs.Length > 0)
            {
                var r = arcs.Max(a => a.RadiusMm!.Value) * Math.Max(Math.Abs(sx), Math.Abs(sy));
                if (r >= MinOpeningWidthMm && r <= MaxOpeningWidthMm)
                    blockWidth = Math.Round(r, 1);
            }

            if (blockWidth is null)
            {
                var pts = block.Entities.SelectMany(be => CadCurveTessellator.ExtractSegments(be))
                    .SelectMany(s => new[] { s.Start, s.End }).ToArray();
                if (pts.Length >= 2)
                {
                    var spanX = (pts.Max(p => p.X) - pts.Min(p => p.X)) * Math.Abs(sx);
                    var spanY = (pts.Max(p => p.Y) - pts.Min(p => p.Y)) * Math.Abs(sy);
                    var major = Math.Max(spanX, spanY);
                    if (major >= MinOpeningWidthMm && major <= MaxOpeningWidthMm)
                        blockWidth = Math.Round(major, 1);
                }
            }
        }

        var width = attrWidth ?? blockWidth ?? defaultWidthMm;
        var widthIsDefault = attrWidth is null && blockWidth is null;
        var insert = new OpeningInsert(id, kind, P2(entity.Points[0]))
        {
            OrientationDeg = entity.RotationDeg ?? 0,
            WidthMm = width,
            SourceEntityId = entity.Id,
            SourceEntityIds = [entity.Id],
            FlipHand = flipHand,
            FlipFacing = flipFacing,
            IsUncertain = uncertain,
            UncertaintyReason = uncertaintyReason
        };

        return new ExtractedOpeningCandidate(insert, width, widthIsDefault, attrHeight, attrSill, familyName, "BlockInsert");
    }

    private static bool TryExtractRectangleOpening(CadEntity poly, out Point2? center, out double width, out double angleDeg)
    {
        center = new Point2(0, 0);
        width = 0;
        angleDeg = 0;

        var pts = poly.Points.Select(P2).ToList();
        if (pts.Count >= 2 && Dist(pts[0], pts[^1]) <= 1.0) pts.RemoveAt(pts.Count - 1);
        if (pts.Count != 4) return false;

        var e0 = Dist(pts[0], pts[1]);
        var e1 = Dist(pts[1], pts[2]);
        var e2 = Dist(pts[2], pts[3]);
        var e3 = Dist(pts[3], pts[0]);
        if (Math.Abs(e0 - e2) > 25.0 || Math.Abs(e1 - e3) > 25.0) return false;

        var minor = Math.Min(e0, e1);
        var major = Math.Max(e0, e1);
        if (minor < 50.0 || minor > MaxJambLengthMm || major < MinOpeningWidthMm || major > MaxOpeningWidthMm)
            return false;

        center = new Point2(pts.Average(p => p.X), pts.Average(p => p.Y));
        var (pA, pB) = e0 >= e1 ? (pts[0], pts[1]) : (pts[1], pts[2]);
        width = major;
        angleDeg = Math.Atan2(pB.Y - pA.Y, pB.X - pA.X) * 180.0 / Math.PI;
        return true;
    }

    private static double? ParseLengthMm(string text)
    {
        var m = NumberRegex().Match(text);
        if (!m.Success || !double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var val) || val <= 0)
            return null;
        if (text.Contains('m', StringComparison.OrdinalIgnoreCase) && !text.Contains("mm", StringComparison.OrdinalIgnoreCase) && !text.Contains("cm", StringComparison.OrdinalIgnoreCase) && val < 20)
            return val * 1000.0;
        if (text.Contains("cm", StringComparison.OrdinalIgnoreCase) || val < 20)
            return val * (val < 10 ? 1000.0 : 10.0);
        return val;
    }

    private static bool TryParseWxH(string text, out double widthMm, out double heightMm)
    {
        widthMm = 0;
        heightMm = 0;
        var m = WxHRegex().Match(text);
        if (!m.Success) return false;
        if (!double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var w) ||
            !double.TryParse(m.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var h) ||
            w <= 0 || h <= 0)
            return false;
        var scale = w < 10 && h < 10 ? 1000.0 : (w < 400 && h < 400 ? 10.0 : 1.0);
        widthMm = w * scale;
        heightMm = h * scale;
        return true;
    }

    private static double NormalizeSweepDeg(double startDeg, double endDeg)
    {
        var sweep = endDeg - startDeg;
        while (sweep <= 0) sweep += 360.0;
        if (sweep > 360.0) sweep %= 360.0;
        return sweep;
    }

    private static Point2 ArcPoint(Point2 c, double r, double deg)
    {
        var rad = deg * Math.PI / 180.0;
        return new Point2(c.X + r * Math.Cos(rad), c.Y + r * Math.Sin(rad));
    }

    private static double AxialAngleDiffDeg(double aDeg, double bDeg)
    {
        var diff = Math.Abs((aDeg - bDeg) % 180.0);
        return diff > 90.0 ? 180.0 - diff : diff;
    }

    private static Point2 P2(Point3 p) => new(p.X, p.Y);
    private static Dictionary<(long X, long Y), List<int>> BuildGrid(Point2[] points, double cell)
    {
        var grid = new Dictionary<(long X, long Y), List<int>>();
        for (var i = 0; i < points.Length; i++)
        {
            var key = ((long)Math.Floor(points[i].X / cell), (long)Math.Floor(points[i].Y / cell));
            if (!grid.TryGetValue(key, out var list)) grid[key] = list = [];
            list.Add(i);
        }
        return grid;
    }

    /// <summary>Indices greater than <paramref name="after"/> in the 3x3 cells around the point, ascending.</summary>
    private static List<int> Neighbours(Dictionary<(long X, long Y), List<int>> grid, Point2 point, double cell, int after)
    {
        var cx = (long)Math.Floor(point.X / cell);
        var cy = (long)Math.Floor(point.Y / cell);
        var result = new List<int>();
        for (var dx = -1; dx <= 1; dx++)
            for (var dy = -1; dy <= 1; dy++)
                if (grid.TryGetValue((cx + dx, cy + dy), out var list))
                    foreach (var k in list) if (k > after) result.Add(k);
        result.Sort();
        return result;
    }

    private static double Dist(Point2 a, Point2 b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    [GeneratedRegex(@"(\d+(?:\.\d+)?)", RegexOptions.CultureInvariant)]
    private static partial Regex NumberRegex();

    [GeneratedRegex(@"(\d+(?:\.\d+)?)\s*[xX×]\s*(\d+(?:\.\d+)?)", RegexOptions.CultureInvariant)]
    private static partial Regex WxHRegex();
}
