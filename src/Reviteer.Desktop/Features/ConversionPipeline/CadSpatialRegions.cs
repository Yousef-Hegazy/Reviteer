using Reviteer.Contracts;

namespace Reviteer.Desktop.Features.ConversionPipeline;

public sealed record CadBoundsMm(double MinX, double MaxX, double MinY, double MaxY);

public sealed record CadSpatialRegion(
    string Id,
    CadBoundsMm BoundsMm,
    int ElementCount,
    IReadOnlyList<string> ElementIds,
    IReadOnlyList<string> Layers,
    string? SampleText);

/// <summary>Detects disconnected 2D spatial regions (e.g., stacked floor plans or elevation details) in a normalized CAD graph.</summary>
public static class CadSpatialRegions
{
    private const double DefaultClusterGapMm = 2000;

    public static IReadOnlyList<CadSpatialRegion> Detect(RawCadGraph graph, IReadOnlySet<string>? activeElementIds = null, double gapMm = DefaultClusterGapMm)
    {
        ArgumentNullException.ThrowIfNull(graph);
        var blocks = graph.Blocks.ToDictionary(b => b.Name, StringComparer.OrdinalIgnoreCase);
        var entries = new List<(CadEntity Entity, CadBoundsMm Bounds)>();
        foreach (var entity in graph.Entities)
        {
            if (activeElementIds is not null && !activeElementIds.Contains(entity.Id)) continue;
            var bounds = ComputeEntityBounds(entity, blocks);
            if (bounds is not null) entries.Add((entity, bounds));
        }

        if (entries.Count < 2) return [];

        var parent = new int[entries.Count];
        for (var i = 0; i < parent.Length; i++) parent[i] = i;
        int Find(int x) => parent[x] == x ? x : (parent[x] = Find(parent[x]));
        void Union(int a, int b)
        {
            var ra = Find(a);
            var rb = Find(b);
            if (ra != rb) parent[rb] = ra;
        }

        for (var i = 0; i < entries.Count; i++)
        {
            var a = entries[i].Bounds;
            for (var j = i + 1; j < entries.Count; j++)
            {
                var b = entries[j].Bounds;
                if (a.MaxX + gapMm >= b.MinX && b.MaxX + gapMm >= a.MinX &&
                    a.MaxY + gapMm >= b.MinY && b.MaxY + gapMm >= a.MinY)
                {
                    Union(i, j);
                }
            }
        }

        var groups = Enumerable.Range(0, entries.Count)
            .GroupBy(Find)
            .Select(g =>
            {
                var members = g.Select(idx => entries[idx]).ToArray();
                var minX = members.Min(m => m.Bounds.MinX);
                var maxX = members.Max(m => m.Bounds.MaxX);
                var minY = members.Min(m => m.Bounds.MinY);
                var maxY = members.Max(m => m.Bounds.MaxY);
                var candidateTexts = members
                    .Select(m => m.Entity.Text?.Trim())
                    .Where(t => !string.IsNullOrWhiteSpace(t) && t.Any(ch => char.IsLetterOrDigit(ch)))
                    .Cast<string>()
                    .ToArray();
                var sample = CadRegionRoleClassifier.FindPreferredTitle(candidateTexts)
                    ?? candidateTexts.FirstOrDefault(t => t.Length is >= 2 and <= 40);
                return new
                {
                    Bounds = new CadBoundsMm(minX, maxX, minY, maxY),
                    Ids = members.Select(m => m.Entity.Id).OrderBy(id => id, StringComparer.Ordinal).ToArray(),
                    Layers = members.Select(m => m.Entity.Layer).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(l => l, StringComparer.OrdinalIgnoreCase).ToArray(),
                    SampleText = sample
                };
            })
            .OrderByDescending(r => r.Bounds.MaxY)
            .ThenBy(r => r.Bounds.MinX)
            .ToArray();

        if (groups.Length <= 1) return [];

        return groups.Select((g, i) => new CadSpatialRegion($"region-{i + 1}", g.Bounds, g.Ids.Length, g.Ids, g.Layers, g.SampleText)).ToArray();
    }

    private static CadBoundsMm? ComputeEntityBounds(CadEntity entity, Dictionary<string, CadBlock> blocks)
    {
        var pts = new List<Point2>();
        CollectPoints(entity, blocks, new HashSet<string>(StringComparer.OrdinalIgnoreCase), 1, 0, 0, 1, 0, 0, pts);
        if (pts.Count == 0) return null;
        return new CadBoundsMm(pts.Min(p => p.X), pts.Max(p => p.X), pts.Min(p => p.Y), pts.Max(p => p.Y));
    }

    private static void CollectPoints(CadEntity entity, Dictionary<string, CadBlock> blocks, HashSet<string> active,
        double a, double b, double c, double d, double tx, double ty, List<Point2> output)
    {
        if (entity.Type.Equals("INSERT", StringComparison.OrdinalIgnoreCase))
        {
            if (entity.BlockName is null || entity.Points.Count == 0 || !blocks.TryGetValue(entity.BlockName, out var block))
                return;
            if (!active.Add(block.Name)) return;
            var p = entity.Points[0];
            var sx = entity.Scale?.X is > 0 or < 0 ? entity.Scale.X : 1;
            var sy = entity.Scale?.Y is > 0 or < 0 ? entity.Scale.Y : 1;
            var rad = (entity.RotationDeg ?? 0) * Math.PI / 180;
            var ia = Math.Cos(rad) * sx;
            var ib = -Math.Sin(rad) * sy;
            var ic = Math.Sin(rad) * sx;
            var id = Math.Cos(rad) * sy;
            var ox = block.BasePoint?.X ?? 0;
            var oy = block.BasePoint?.Y ?? 0;
            var itx = p.X - ia * ox - ib * oy;
            var ity = p.Y - ic * ox - id * oy;
            foreach (var child in block.Entities)
                CollectPoints(child, blocks, active, a * ia + b * ic, a * ib + b * id, c * ia + d * ic, c * ib + d * id, a * itx + b * ity + tx, c * itx + d * ity + ty, output);
            active.Remove(block.Name);
            return;
        }
        if ((entity.Type.Equals("CIRCLE", StringComparison.OrdinalIgnoreCase) || entity.Type.Equals("ARC", StringComparison.OrdinalIgnoreCase)) &&
            entity.Points.Count > 0 && entity.RadiusMm is > 0 and var radius)
        {
            var center = entity.Points[0];
            var scale = Math.Max(Math.Sqrt(a * a + c * c), Math.Sqrt(b * b + d * d));
            var r = radius * (scale > 0 ? scale : 1);
            var cx = a * center.X + b * center.Y + tx;
            var cy = c * center.X + d * center.Y + ty;
            output.Add(new(cx - r, cy - r));
            output.Add(new(cx + r, cy + r));
            return;
        }
        foreach (var pt in entity.Points)
            output.Add(new(a * pt.X + b * pt.Y + tx, c * pt.X + d * pt.Y + ty));
    }
}
