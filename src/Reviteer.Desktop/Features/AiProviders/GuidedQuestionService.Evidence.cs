using Reviteer.Contracts;
using Reviteer.Desktop.Features.ConversionPipeline;
using Reviteer.Enrichment.Features.ConversionSkills;
using Reviteer.Enrichment.Features.PreflightDiagnostics;

namespace Reviteer.Desktop.Features.AiProviders;

public sealed partial class GuidedQuestionService
{
    private sealed record GuidedPreflightEvidence(
        ConversionEvidence Evidence,
        IReadOnlyList<string> SourceElementIds);

    private static IReadOnlyList<GuidedPreflightEvidence> BuildGuidedPreflightEvidence(ConversionPreview current)
    {
        var entityLayers = current.RawCadGraph.Entities
            .GroupBy(entity => entity.Id, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First().Layer, StringComparer.Ordinal);
        var groups = current.Diagnostics
            .Where(item => item.Severity == PreflightSeverity.Amber &&
                item.ReasonCode != PreflightReasonCodes.FallbackFamily &&
                !string.Equals(item.SuggestedRemappings.FirstOrDefault()?.Category, "Ignore", StringComparison.OrdinalIgnoreCase))
            .GroupBy(item => (
                item.ReasonCode,
                CadLayer: entityLayers.GetValueOrDefault(item.ElementId),
                SourceElementId: entityLayers.ContainsKey(item.ElementId) ? null : item.ElementId,
                SuggestedCategory: item.SuggestedRemappings.Count > 0 ? item.SuggestedRemappings[0].Category : null,
                Decision: Classify(item)))
            .OrderBy(group => group.Key.Decision)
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
            var suggestedPart = string.IsNullOrWhiteSpace(group.Key.SuggestedCategory) ? "" : $", suggested: {group.Key.SuggestedCategory}";
            var fact = $"{layerPart} ({count} element{(count == 1 ? "" : "s")}{suggestedPart}) — {group.Key.ReasonCode}";
            if (fact.Length > 300) fact = fact[..300];
            var evidenceId = StableEvidenceId("preflight", group.Key.Decision.ToString(), group.Key.ReasonCode,
                group.Key.CadLayer?.ToUpperInvariant() ?? "", group.Key.SourceElementId ?? "",
                group.Key.SuggestedCategory ?? "", string.Join("|", sourceElementIds));
            return new GuidedPreflightEvidence(new ConversionEvidence(evidenceId, group.Key.Decision, fact), sourceElementIds);
        }).ToList();

        if (groups.Length > 31)
            evidence.Add(new(new ConversionEvidence("preflight-truncated", ConversionDecision.WallsAndFamilies,
                $"{groups.Length - 31} additional diagnostic groups are not included in the guided evidence summary."), []));
        return evidence;
    }
}
