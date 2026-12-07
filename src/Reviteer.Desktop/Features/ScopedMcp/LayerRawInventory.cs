using System.Globalization;
using Reviteer.Contracts;
using Reviteer.Enrichment.Features.DeterministicMapping;

namespace Reviteer.Desktop.Features.ScopedMcp;

/// <summary>
/// Local, deterministic per-layer facts about the drawing. Only compact summaries leave the machine (NFR-14);
/// the DWG and its geometry are never sent.
/// </summary>
public static class LayerRawInventory
{
    public const int MaxSampleTexts = 8;
    public const int MaxBlockNames = 8;

    public static IReadOnlyList<McpLayerSummary> Summarize(RawCadGraph graph)
    {
        ArgumentNullException.ThrowIfNull(graph);
        var hints = LayerContentIndex.Build(graph.Entities, graph.Blocks);
        return graph.Entities.GroupBy(entity => entity.Layer, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(group => group.Count())
            .ThenBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
            .Select(group => SummarizeLayer(group.Key, group.ToArray(), hints.GetValueOrDefault(group.Key)))
            .ToArray();
    }

    public static McpLayerSummary SummarizeLayer(string layer, IReadOnlyList<CadEntity> entities, LayerContentHint? hint)
    {
        var types = entities.GroupBy(entity => entity.Type.ToUpperInvariant(), StringComparer.Ordinal)
            .OrderByDescending(group => group.Count()).ThenBy(group => group.Key, StringComparer.Ordinal)
            .Take(8).ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        var texts = entities.Where(IsText).Where(entity => !string.IsNullOrWhiteSpace(entity.Text))
            .OrderBy(entity => entity.Id, StringComparer.Ordinal)
            .Select(entity => new McpLayerTextSample(
                ScopedMcpInputGuard.SanitizeText(entity.Text, 40), entity.TextHeightMm is { } h ? Math.Round(h, 1) : null,
                Math.Round(entity.Points.FirstOrDefault()?.X ?? 0), Math.Round(entity.Points.FirstOrDefault()?.Y ?? 0)))
            .DistinctBy(sample => sample.Text, StringComparer.Ordinal).Take(MaxSampleTexts).ToArray();
        var blocks = entities.Where(entity => !string.IsNullOrWhiteSpace(entity.BlockName))
            .GroupBy(entity => entity.BlockName!, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(group => group.Count()).ThenBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
            .Take(MaxBlockNames).Select(group => $"{ScopedMcpInputGuard.SanitizeText(group.Key, 40)} x{group.Count()}").ToArray();
        var points = entities.SelectMany(entity => entity.Points).Where(p => double.IsFinite(p.X) && double.IsFinite(p.Y)).ToArray();
        IReadOnlyList<double> bounds = points.Length == 0 ? [] :
            [Math.Round(points.Min(p => p.X)), Math.Round(points.Min(p => p.Y)), Math.Round(points.Max(p => p.X)), Math.Round(points.Max(p => p.Y))];
        var pairs = ParallelPairAnalyzer.Analyze(entities);
        return new McpLayerSummary(
            ScopedMcpInputGuard.SanitizeText(layer, 128), entities.Count, types, texts, blocks, bounds,
            pairs.PairCount, pairs.PairCount > 0 ? Math.Round(pairs.MedianSpacingMm) : null,
            hint is { Kind: not LayerContentKind.None } ? $"{hint.Kind}: {hint.Reason}" : null);
    }

    /// <summary>Compact one-line fact for AI evidence (max 300 characters).</summary>
    public static string ToFact(McpLayerSummary s)
    {
        var parts = new List<string>
        {
            $"Raw facts for CAD layer '{s.Layer}': {string.Join(", ", s.EntityTypes.Select(kv => $"{kv.Value} {kv.Key}"))}"
        };
        if (s.BoundsMm.Count == 4) parts.Add(FormattableString.Invariant($"bbox {s.BoundsMm[0]:0},{s.BoundsMm[1]:0}..{s.BoundsMm[2]:0},{s.BoundsMm[3]:0}mm"));
        if (s.SampleTexts.Count > 0)
            parts.Add("texts " + string.Join(" | ", s.SampleTexts.Select(t => t.TextHeightMm is { } h
                ? string.Create(CultureInfo.InvariantCulture, $"\"{t.Text}\"(h{h:0})") : $"\"{t.Text}\"")));
        if (s.BlockNames.Count > 0) parts.Add("blocks " + string.Join(", ", s.BlockNames.Take(4)));
        if (s.ParallelPairs > 0) parts.Add(FormattableString.Invariant($"{s.ParallelPairs} parallel pairs, median {s.MedianPairSpacingMm:0}mm"));
        if (s.ContentHint is not null) parts.Add("content looks like " + s.ContentHint);
        var fact = string.Join("; ", parts);
        return fact.Length <= 300 ? fact : fact[..297] + "...";
    }

    public static IReadOnlyList<string> Sample(RawCadGraph graph, string layer, string kind, int n)
    {
        var count = Math.Clamp(n <= 0 ? MaxSampleTexts : n, 1, 20);
        var wanted = (kind ?? "text").Trim().ToUpperInvariant();
        Func<CadEntity, bool> match = wanted switch
        {
            "TEXT" => IsText,
            "BLOCK" or "INSERT" => entity => entity.Type.Equals("INSERT", StringComparison.OrdinalIgnoreCase),
            "POLYLINE" => entity => entity.Type.Contains("POLYLINE", StringComparison.OrdinalIgnoreCase),
            _ => entity => entity.Type.Equals(wanted, StringComparison.OrdinalIgnoreCase)
        };
        return graph.Entities.Where(entity => string.Equals(entity.Layer, layer, StringComparison.OrdinalIgnoreCase) && match(entity))
            .OrderBy(entity => entity.Id, StringComparer.Ordinal).Take(count).Select(Describe).ToArray();
    }

    private static string Describe(CadEntity entity)
    {
        var first = entity.Points.FirstOrDefault();
        var where = first is null ? "" : FormattableString.Invariant($" @{first.X:0},{first.Y:0}");
        var last = entity.Points.Count > 1 ? FormattableString.Invariant($"->{entity.Points[^1].X:0},{entity.Points[^1].Y:0}") : "";
        var detail = IsText(entity) ? $" \"{ScopedMcpInputGuard.SanitizeText(entity.Text, 60)}\"" +
                (entity.TextHeightMm is { } h ? FormattableString.Invariant($" h{h:0}") : "")
            : entity.BlockName is not null ? $" block {ScopedMcpInputGuard.SanitizeText(entity.BlockName, 40)}" : "";
        return $"{entity.Type.ToUpperInvariant()}{where}{last}{detail}";
    }

    private static bool IsText(CadEntity e) =>
        e.Type.Equals("TEXT", StringComparison.OrdinalIgnoreCase) || e.Type.Equals("MTEXT", StringComparison.OrdinalIgnoreCase);
}
