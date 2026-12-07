using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Reviteer.Contracts;
using Reviteer.Enrichment.Features.DeterministicMapping;

namespace Reviteer.Desktop.Features.ScopedMcp;

/// <summary>
/// Pure, read-only queries over the full parsed drawing (<see cref="RawCadGraph"/>) behind the
/// <c>reviteer.drawing.*</c> tools. Each query returns compact one-line items; the tool pages and byte-caps them.
/// Why tools and not a file upload: DeepSeek cannot read DWG binary and a DXF text export exceeds its input limit,
/// so the model pulls only the slices it needs (see docs/ai-response-diagnostics.md, "Why tools, not file upload").
/// </summary>
internal static class DrawingQueries
{
    public static IReadOnlyList<string> Overview(RawCadGraph g)
    {
        var points = g.Entities.SelectMany(e => e.Points).Where(Finite).ToArray();
        var lines = new List<string>
        {
            $"units {g.Units}; {g.Layers.Count} layers; {g.Entities.Count} entities; {g.Blocks.Count} block definitions",
            points.Length == 0 ? "no geometry" : Inv($"bbox {points.Min(p => p.X):0},{points.Min(p => p.Y):0}..{points.Max(p => p.X):0},{points.Max(p => p.Y):0}"),
            "entity types: " + string.Join(", ", g.Entities.GroupBy(e => e.Type.ToUpperInvariant()).OrderByDescending(x => x.Count())
                .Take(12).Select(x => $"{x.Key} {x.Count()}")),
            Inv($"texts {g.Entities.Count(IsText)}; inserts {g.Entities.Count(IsInsert)}")
        };
        var xrefs = g.Entities.Select(e => e.XrefPath).Concat(g.Blocks.Select(b => b.XrefPath))
            .Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => Path.GetFileName(p!)).Distinct().Take(10).ToArray();
        if (xrefs.Length > 0) lines.Add("xrefs: " + string.Join(", ", xrefs.Select(x => ScopedMcpInputGuard.SanitizeText(x, 60))));
        foreach (var d in g.Diagnostics.Take(10)) lines.Add($"diagnostic {d.Code} {d.EntityType} on {d.Layer} x{d.Count}");
        return lines;
    }

    public static IReadOnlyList<string> Layers(RawCadGraph g)
    {
        var counts = g.Entities.GroupBy(e => e.Layer, StringComparer.OrdinalIgnoreCase).ToDictionary(x => x.Key, x => x.ToArray(), StringComparer.OrdinalIgnoreCase);
        return g.Layers.Select(l => l.Name).Concat(counts.Keys).Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(n => counts.TryGetValue(n, out var e) ? e.Length : 0).ThenBy(n => n, StringComparer.OrdinalIgnoreCase)
            .Select(n =>
            {
                var es = counts.GetValueOrDefault(n) ?? [];
                var mix = string.Join(",", es.GroupBy(e => e.Type.ToUpperInvariant()).OrderByDescending(x => x.Count()).Take(5).Select(x => $"{x.Key} {x.Count()}"));
                var visible = g.Layers.FirstOrDefault(l => string.Equals(l.Name, n, StringComparison.OrdinalIgnoreCase))?.IsVisible == false ? " hidden" : "";
                return $"{Clean(n, 80)}: {es.Length} entities ({mix}){visible}";
            }).ToArray();
    }

    public static IReadOnlyList<string> Entities(RawCadGraph g, string? layer, string? kind, IReadOnlyList<double>? bbox) =>
        g.Entities.Where(e => LayerMatches(e, layer) && KindMatches(e, kind) && InBbox(e, bbox))
            .OrderBy(e => e.Id, StringComparer.Ordinal).Select(Describe).ToArray();

    public static IReadOnlyList<string> Texts(RawCadGraph g, string? layer, string? pattern)
    {
        var regex = CompilePattern(pattern);
        var items = g.Entities.Where(e => IsText(e) && !string.IsNullOrWhiteSpace(e.Text) && LayerMatches(e, layer) && (regex?.IsMatch(e.Text!) ?? true))
            .OrderBy(e => e.Id, StringComparer.Ordinal).Select(Describe);
        var attributes = g.Entities.Where(e => LayerMatches(e, layer) && e.Attributes is { Count: > 0 })
            .SelectMany(e => e.Attributes!.Where(a => regex?.IsMatch(a.Value ?? "") ?? true).Select(a => AttributeLine(e, a)));
        return items.Concat(attributes).ToArray();
    }

    public static IReadOnlyList<string> Blocks(RawCadGraph g, string? pattern)
    {
        var regex = CompilePattern(pattern);
        var inserts = g.Entities.Where(IsInsert).Where(e => !string.IsNullOrWhiteSpace(e.BlockName))
            .GroupBy(e => e.BlockName!, StringComparer.OrdinalIgnoreCase).ToDictionary(x => x.Key, x => x.ToArray(), StringComparer.OrdinalIgnoreCase);
        return g.Blocks.Where(b => regex?.IsMatch(b.Name) ?? true).OrderByDescending(b => inserts.TryGetValue(b.Name, out var i) ? i.Length : 0)
            .ThenBy(b => b.Name, StringComparer.OrdinalIgnoreCase).Select(b =>
            {
                var used = inserts.GetValueOrDefault(b.Name) ?? [];
                var mix = string.Join(",", b.Entities.GroupBy(e => e.Type.ToUpperInvariant()).OrderByDescending(x => x.Count()).Take(4).Select(x => $"{x.Key} {x.Count()}"));
                var tags = b.Attributes.Count > 0 ? "; attrs " + string.Join("|", b.Attributes.Take(4).Select(a => $"{Clean(a.Tag, 20)}={Clean(a.Value, 24)}")) : "";
                var layers = string.Join(",", used.Select(e => e.Layer).Distinct(StringComparer.OrdinalIgnoreCase).Take(3).Select(l => Clean(l, 40)));
                var xref = string.IsNullOrWhiteSpace(b.XrefPath) ? "" : "; xref";
                return $"block {Clean(b.Name, 60)}: {used.Length} inserts{(layers.Length > 0 ? $" on {layers}" : "")}; content {mix}{tags}{xref}";
            }).ToArray();
    }

    public static IReadOnlyList<string> Nearby(RawCadGraph g, double x, double y, double radiusMm)
    {
        var r = Math.Clamp(radiusMm, 1, 100_000);
        return g.Entities.Select(e => (Entity: e, Distance: Distance(e, x, y)))
            .Where(t => t.Distance <= r).OrderBy(t => t.Distance).ThenBy(t => t.Entity.Id, StringComparer.Ordinal)
            .Select(t => Inv($"d{t.Distance:0} ") + Describe(t.Entity)).ToArray();
    }

    /// <summary>Parallel-pair count and spacing histogram (20 mm bins) for one layer: the wall-thickness evidence.</summary>
    public static IReadOnlyList<string> Measure(RawCadGraph g, string? layer)
    {
        var entities = g.Entities.Where(e => LayerMatches(e, layer)).ToArray();
        var stats = ParallelPairAnalyzer.Analyze(entities);
        if (stats.PairCount == 0) return [$"{stats.SegmentCount} segments, no parallel pairs {ParallelPairAnalyzer.MinWallSpacingMm:0}-{ParallelPairAnalyzer.MaxWallSpacingMm:0} mm apart"];
        var lines = new List<string>
        {
            Inv($"{stats.SegmentCount} segments, {stats.PairCount} pairs ({stats.PairedFraction:P0} paired); spacing min {stats.MinSpacingMm:0} median {stats.MedianSpacingMm:0} max {stats.MaxSpacingMm:0} mm")
        };
        lines.AddRange(stats.Spacings.GroupBy(s => (int)(s / 20) * 20).OrderBy(b => b.Key).Select(b => Inv($"{b.Key}-{b.Key + 20} mm: {b.Count()} pairs")));
        return lines;
    }

    public static string Describe(CadEntity e)
    {
        var first = e.Points.FirstOrDefault();
        var where = first is null ? "" : Inv($" @{first.X:0},{first.Y:0}");
        var last = e.Points.Count > 1 ? Inv($"->{e.Points[^1].X:0},{e.Points[^1].Y:0}") : "";
        var extra = IsText(e) ? $" \"{Clean(e.Text, 80)}\"" + (e.TextHeightMm is { } h ? Inv($" h{h:0}") : "")
            : e.BlockName is not null ? $" block {Clean(e.BlockName, 40)}"
            : e.RadiusMm is { } r ? Inv($" r{r:0}") : e.IsClosed == true ? " closed" : "";
        return $"{e.Id} {e.Type.ToUpperInvariant()} [{Clean(e.Layer, 40)}]{where}{last}{extra}";
    }

    private static string AttributeLine(CadEntity e, CadBlockTag a) =>
        $"{e.Id} ATTRIB [{Clean(a.Layer ?? e.Layer, 40)}] block {Clean(e.BlockName, 40)} {Clean(a.Tag, 20)}=\"{Clean(a.Value, 60)}\"";

    private static Regex? CompilePattern(string? pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern)) return null;
        if (pattern.Length > 120) throw new McpToolException("INVALID_ARGUMENT", "Pattern is too long.");
        try { return new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50)); }
        catch (ArgumentException) { return new Regex(Regex.Escape(pattern), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50)); }
    }

    private static bool LayerMatches(CadEntity e, string? layer) =>
        string.IsNullOrWhiteSpace(layer) || string.Equals(e.Layer, layer, StringComparison.OrdinalIgnoreCase);

    private static bool KindMatches(CadEntity e, string? kind) => (kind ?? "").Trim().ToUpperInvariant() switch
    {
        "" => true,
        "TEXT" => IsText(e),
        "BLOCK" or "INSERT" => IsInsert(e),
        "POLYLINE" => e.Type.Contains("POLYLINE", StringComparison.OrdinalIgnoreCase),
        var k => e.Type.Equals(k, StringComparison.OrdinalIgnoreCase)
    };

    private static bool InBbox(CadEntity e, IReadOnlyList<double>? b) =>
        b is not { Count: 4 } || e.Points.Any(p => p.X >= Math.Min(b[0], b[2]) && p.X <= Math.Max(b[0], b[2]) && p.Y >= Math.Min(b[1], b[3]) && p.Y <= Math.Max(b[1], b[3]));

    private static double Distance(CadEntity e, double x, double y) =>
        e.Points.Where(Finite).Select(p => Math.Sqrt((p.X - x) * (p.X - x) + (p.Y - y) * (p.Y - y))).DefaultIfEmpty(double.MaxValue).Min();

    private static bool Finite(Point3 p) => double.IsFinite(p.X) && double.IsFinite(p.Y);
    private static bool IsText(CadEntity e) => e.Type.Equals("TEXT", StringComparison.OrdinalIgnoreCase) || e.Type.Equals("MTEXT", StringComparison.OrdinalIgnoreCase);
    private static bool IsInsert(CadEntity e) => e.Type.Equals("INSERT", StringComparison.OrdinalIgnoreCase);
    private static string Clean(string? v, int max) => ScopedMcpInputGuard.SanitizeText(v, max);
    private static string Inv(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);

    /// <summary>Takes whole items until the serialized page would pass <paramref name="maxBytes"/>.</summary>
    public static IReadOnlyList<string> Cap(IReadOnlyList<string> items, int skip, int pageSize, int maxBytes, out bool hasMore)
    {
        var page = new List<string>();
        var bytes = 0;
        foreach (var item in items.Skip(skip).Take(pageSize))
        {
            var cost = Encoding.UTF8.GetByteCount(item) + 6;
            if (page.Count > 0 && bytes + cost > maxBytes) break;
            page.Add(item.Length > 400 ? item[..400] : item);
            bytes += cost;
        }
        hasMore = skip + page.Count < items.Count;
        return page;
    }
}
