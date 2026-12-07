using Reviteer.Contracts;
using Reviteer.Desktop.Features.ConversionPipeline;
using Reviteer.Enrichment.Features.ConversionSkills;
using Reviteer.Enrichment.Features.PreflightDiagnostics;

namespace Reviteer.Desktop.Features.AiProviders;

public sealed partial class GuidedQuestionService
{
    internal sealed record GuidedPreflightEvidence(
        ConversionEvidence Evidence,
        IReadOnlyList<string> SourceElementIds,
        bool LowPriority = false);

    public const int MaxLayerFactEvidence = 8;
    public const string LayerFactsIdPrefix = "layer-facts-";

    /// <summary>
    /// Raw per-layer drawing facts so the model can verify (and correct) the app's pre-classification.
    /// Layers with open diagnostics come first, then layers the app guessed as "ignore" (low priority), then the largest layers.
    /// </summary>
    internal static List<ConversionEvidence> BuildLayerRawEvidence(ConversionPreview current)
    {
        var summaries = ScopedMcp.LayerRawInventory.Summarize(current.RawCadGraph);
        if (summaries.Count == 0) return [];
        var entityLayers = current.RawCadGraph.Entities
            .GroupBy(entity => entity.Id, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First().Layer, StringComparer.Ordinal);
        var flagged = current.Diagnostics.Where(item => item.Severity == PreflightSeverity.Amber)
            .Select(item => entityLayers.GetValueOrDefault(item.ElementId)).Where(layer => layer is not null)
            .GroupBy(layer => layer!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase);
        return summaries
            .OrderBy(summary => flagged.ContainsKey(summary.Layer) ? 0 : 1)
            .ThenByDescending(summary => flagged.GetValueOrDefault(summary.Layer))
            .Take(MaxLayerFactEvidence)
            .Select(summary => new ConversionEvidence(
                StableEvidenceId("layer-facts", summary.Layer.ToUpperInvariant()),
                ConversionDecision.WallsAndFamilies, ScopedMcp.LayerRawInventory.ToFact(summary)))
            .ToList();
    }

    internal static List<GuidedPreflightEvidence> BuildGuidedPreflightEvidence(ConversionPreview current)
    {
        var entityLayers = current.RawCadGraph.Entities
            .GroupBy(entity => entity.Id, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First().Layer, StringComparer.Ordinal);
        var groups = current.Diagnostics
            .Where(item => item.Severity == PreflightSeverity.Amber &&
                item.ReasonCode != PreflightReasonCodes.FallbackFamily)
            .GroupBy(item => (
                item.ReasonCode,
                CadLayer: entityLayers.GetValueOrDefault(item.ElementId),
                SourceElementId: entityLayers.ContainsKey(item.ElementId) ? null : item.ElementId,
                SuggestedCategory: item.SuggestedRemappings.Count > 0 ? item.SuggestedRemappings[0].Category : null,
                Decision: Classify(item)))
            .OrderBy(group => IsIgnoreGuess(group.Key.SuggestedCategory))
            .ThenBy(group => group.Key.Decision)
            .ThenBy(group => group.Key.ReasonCode, StringComparer.Ordinal)
            .ThenBy(group => group.Key.CadLayer, StringComparer.Ordinal)
            .ToArray();

        var evidence = groups.Take(31).Select(group =>
        {
            var sourceElementIds = group.Select(item => item.ElementId)
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            var count = sourceElementIds.Length;
            var layerPart = !string.IsNullOrWhiteSpace(group.Key.CadLayer)
                ? $"CAD layer '{group.Key.CadLayer}'"
                : $"Source element ID '{group.Key.SourceElementId}'";
            var ignoreGuess = IsIgnoreGuess(group.Key.SuggestedCategory);
            var suggestedPart = string.IsNullOrWhiteSpace(group.Key.SuggestedCategory) ? ""
                : ignoreGuess ? ", app guessed: ignore (low priority, verify against raw facts)"
                : $", suggested: {group.Key.SuggestedCategory}";
            var fact = $"{layerPart} ({count} element{(count == 1 ? "" : "s")}{suggestedPart}) — {group.Key.ReasonCode}";
            if (fact.Length > 300) fact = fact[..300];
            var evidenceId = StableEvidenceId("preflight", group.Key.Decision.ToString(), group.Key.ReasonCode,
                group.Key.CadLayer?.ToUpperInvariant() ?? "", group.Key.SourceElementId ?? "",
                group.Key.SuggestedCategory ?? "", string.Join("|", sourceElementIds));
            return new GuidedPreflightEvidence(new ConversionEvidence(evidenceId, group.Key.Decision, fact), sourceElementIds, ignoreGuess);
        }).ToList();

        if (groups.Length > 31)
            evidence.Add(new(new ConversionEvidence("preflight-truncated", ConversionDecision.WallsAndFamilies,
                $"{groups.Length - 31} additional diagnostic groups are not included in the guided evidence summary."), []));
        return evidence;
    }

    private static bool IsIgnoreGuess(string? category) => string.Equals(category, "Ignore", StringComparison.OrdinalIgnoreCase);
}
