using System.Globalization;
using System.Text.RegularExpressions;
using Reviteer.Contracts;

namespace Reviteer.Enrichment.Features.DeterministicMapping;

public enum LayerContentKind { None, HeightAnnotations, RoomLabels, Walls, Doors, Windows }

public sealed record LayerContentHint(LayerContentKind Kind, double Confidence, string Reason)
{
    public static LayerContentHint None { get; } = new(LayerContentKind.None, 0, "");
}

/// <summary>
/// Deterministic classification of a layer by what is drawn on it, independent of its name:
/// level-like numeric texts, short words inside closed regions, parallel line pairs at wall spacing,
/// and blocks with door-swing or window-glazing geometry.
/// </summary>
public static partial class LayerContentClassifier
{
    private const double MinShare = 0.7;

    public static LayerContentHint Classify(
        IReadOnlyList<CadEntity> layerEntities,
        IReadOnlyDictionary<string, CadBlock>? blocks = null,
        IReadOnlyList<IReadOnlyList<Point3>>? closedRegions = null)
    {
        ArgumentNullException.ThrowIfNull(layerEntities);
        var texts = layerEntities.Where(IsText).Select(e => (e.Text ?? "").Trim()).Where(t => t.Length > 0).ToArray();
        if (texts.Length >= 3 && texts.Length >= layerEntities.Count * MinShare)
        {
            var heightShare = texts.Count(IsHeightText) / (double)texts.Length;
            if (heightShare >= MinShare)
                return new(LayerContentKind.HeightAnnotations, heightShare, $"{texts.Length} numeric texts with level-like values");
            if (closedRegions is { Count: > 0 })
            {
                var words = layerEntities.Where(e => IsText(e) && IsRoomWord((e.Text ?? "").Trim())).ToArray();
                var inside = words.Count(e => e.Points.Count > 0 && closedRegions.Any(region => Contains(region, e.Points[0])));
                if (words.Length >= texts.Length * MinShare && inside >= Math.Max(2, words.Length * 0.6))
                    return new(LayerContentKind.RoomLabels, (double)inside / words.Length, $"{inside} short words inside closed regions");
            }
        }

        if (blocks is not null)
        {
            var inserts = layerEntities.Where(e => e.Type.Equals("INSERT", StringComparison.OrdinalIgnoreCase) && e.BlockName is not null).ToArray();
            if (inserts.Length > 0)
            {
                var kinds = inserts.Select(e => blocks.TryGetValue(e.BlockName!, out var block) ? ClassifyBlock(block) : LayerContentKind.None).ToArray();
                foreach (var kind in new[] { LayerContentKind.Doors, LayerContentKind.Windows })
                {
                    var share = kinds.Count(k => k == kind) / (double)inserts.Length;
                    if (share >= MinShare) return new(kind, share, $"{kinds.Count(k => k == kind)} blocks with {(kind == LayerContentKind.Doors ? "door-swing" : "window-glazing")} geometry");
                }
            }
        }

        var stats = ParallelPairAnalyzer.Analyze(layerEntities);
        if (stats.SegmentCount >= 4 && stats.PairCount >= 2 && stats.PairedFraction >= 0.6)
            return new(LayerContentKind.Walls, stats.PairedFraction, $"{stats.PairCount} parallel line pairs, median spacing {stats.MedianSpacingMm:0} mm");
        return LayerContentHint.None;
    }

    public static LayerContentKind ClassifyBlock(CadBlock block)
    {
        var arcs = block.Entities.Count(e => e.Type.Equals("ARC", StringComparison.OrdinalIgnoreCase));
        var lines = block.Entities.Where(e => e.Type.Equals("LINE", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (arcs >= 1 && lines.Length >= 1) return LayerContentKind.Doors;
        if (arcs == 0 && lines.Length >= 3 && ParallelPairAnalyzer.Analyze(lines).PairCount >= 2) return LayerContentKind.Windows;
        return LayerContentKind.None;
    }

    /// <summary>Level-like value: 2.0-6.0 m (optionally with H=/m) or an integer 2000-6000 mm.</summary>
    public static bool IsHeightText(string text)
    {
        var match = HeightText().Match(text);
        if (!match.Success) return false;
        var raw = match.Groups[1].Value.Replace(',', '.');
        if (!double.TryParse(raw, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)) return false;
        return raw.Contains('.') ? value is >= 2.0 and <= 6.0 : value is >= 2000 and <= 6000;
    }

    private static bool IsRoomWord(string text) => text.Length is >= 2 and <= 24 && RoomWord().IsMatch(text) && !IsHeightText(text);
    private static bool IsText(CadEntity e) => e.Type.Equals("TEXT", StringComparison.OrdinalIgnoreCase) || e.Type.Equals("MTEXT", StringComparison.OrdinalIgnoreCase);

    public static bool Contains(IReadOnlyList<Point3> polygon, Point3 point)
    {
        var inside = false;
        for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
        {
            var a = polygon[i];
            var b = polygon[j];
            if ((a.Y > point.Y) != (b.Y > point.Y) && point.X < (b.X - a.X) * (point.Y - a.Y) / (b.Y - a.Y) + a.X) inside = !inside;
        }
        return inside;
    }

    [GeneratedRegex(@"^(?:H\s*=\s*)?([+]?\d{1,4}(?:[.,]\d{1,3})?)\s*(?:m|M)?$", RegexOptions.CultureInvariant)]
    private static partial Regex HeightText();
    [GeneratedRegex(@"^[\p{L}][\p{L}\p{M}\s./&'-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex RoomWord();
}

public static class LayerContentIndex
{
    private const int MaxClosedRegions = 2000;

    /// <summary>Content hints per layer (case-insensitive) for the given layers; layers without a recognisable pattern are omitted.</summary>
    public static IReadOnlyDictionary<string, LayerContentHint> Build(
        IReadOnlyList<CadEntity> entities, IEnumerable<CadBlock> blocks, IEnumerable<string>? onlyLayers = null)
    {
        var blockByName = new Dictionary<string, CadBlock>(StringComparer.OrdinalIgnoreCase);
        foreach (var block in blocks) blockByName.TryAdd(block.Name, block);
        var regions = entities
            .Where(e => e.IsClosed == true && e.Points.Count >= 3 && e.Type.Contains("POLYLINE", StringComparison.OrdinalIgnoreCase))
            .Take(MaxClosedRegions).Select(e => e.Points).ToArray();
        var wanted = onlyLayers is null ? null : new HashSet<string>(onlyLayers, StringComparer.OrdinalIgnoreCase);
        var result = new Dictionary<string, LayerContentHint>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in entities.GroupBy(e => e.Layer, StringComparer.OrdinalIgnoreCase))
        {
            if (wanted is not null && !wanted.Contains(group.Key)) continue;
            var hint = LayerContentClassifier.Classify(group.ToArray(), blockByName, regions);
            if (hint.Kind != LayerContentKind.None) result[group.Key] = hint;
        }
        return result;
    }
}
