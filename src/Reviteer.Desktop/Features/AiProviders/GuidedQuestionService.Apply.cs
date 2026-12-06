using Reviteer.Contracts;
using Reviteer.Desktop.Features.ConversionPipeline;
using Reviteer.Desktop.Features.ScopedMcp;
using Reviteer.Enrichment.Features.PreflightDiagnostics;

namespace Reviteer.Desktop.Features.AiProviders;

public sealed partial class GuidedQuestionService
{
    private const double DefaultProposalHeightMm = 3000;

    /// <summary>
    /// Applies the mapping effect of an accepted answer (change mapping / exclude) through the local build
    /// authority. Answering is the user's confirmation. Returns true when the preview changed and must be revalidated.
    /// </summary>
    private async Task<bool> ApplyAnswerOverrideAsync(Intent intent, string questionId, CancellationToken token)
    {
        if (localBuildAuthority is null || intent.Session.GetPendingOverride(questionId) is not { } pending)
            return false;

        ConversionRequest request;
        ConversionPreview? current;
        long revision;
        try
        {
            (request, current, revision) = preview.CaptureActive();
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        if (current?.Fingerprint is not { } fingerprint || revision != intent.PreviewRevision ||
            !string.Equals(fingerprint, intent.Fingerprint, StringComparison.Ordinal))
        {
            return false;
        }

        var mappingEvidence = await BuildGuidedMappingEvidenceAsync(current, request, token).ConfigureAwait(false);
        var proposals = BuildAnswerProposals(current, pending.Question, pending.Effect, mappingEvidence);
        if (proposals.Count == 0)
            return false;

        try
        {
            await localBuildAuthority.ApplyReviewedMappingsAsync(
                new LocalMappingApplyRequest(intent.Id, revision, fingerprint, proposals), token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or IOException
            or UnauthorizedAccessException or McpToolException)
        {
            return false;
        }

        intent.Session.MarkOverrideApplied(questionId);
        return true;
    }

    private static IReadOnlyList<McpMappingProposalInput> BuildAnswerProposals(
        ConversionPreview current,
        ConversionQuestion question,
        GuidedQuestionOptionEffect effect,
        GuidedMappingEvidence mappingEvidence)
    {
        var levelName = current.SemanticModel.Levels.Select(level => level.Name)
            .FirstOrDefault(name => !string.IsNullOrWhiteSpace(name));
        if (levelName is null)
            return [];

        var layerByElementId = current.RawCadGraph.Entities
            .Where(entity => !string.IsNullOrWhiteSpace(entity.Id) && !string.IsNullOrWhiteSpace(entity.Layer))
            .GroupBy(entity => entity.Id, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First().Layer, StringComparer.Ordinal);
        var evidenceIds = question.EvidenceIds.ToHashSet(StringComparer.Ordinal);
        var preflightSources = BuildGuidedPreflightEvidence(current)
            .Where(item => evidenceIds.Contains(item.Evidence.Id))
            .SelectMany(item => item.SourceElementIds)
            .ToHashSet(StringComparer.Ordinal);

        var layers = preflightSources.Select(id => layerByElementId.GetValueOrDefault(id)).OfType<string>()
            .Concat(evidenceIds.Select(id => mappingEvidence.ProfileLayerByEvidenceId.GetValueOrDefault(id)).OfType<string>())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .Take(ScopedMcpInputGuard.MaxProposalsPerCall)
            .ToArray();

        var proposals = new List<McpMappingProposalInput>();
        foreach (var layer in layers)
        {
            string category;
            string family;
            if (effect == GuidedQuestionOptionEffect.Exclude)
            {
                (category, family) = ("Ignore", "Excluded");
            }
            else
            {
                // Only a concrete suggestion from the preflight engine is applied; never guess a new mapping.
                var suggestion = current.Diagnostics
                    .Where(item => layerByElementId.GetValueOrDefault(item.ElementId) is { } itemLayer &&
                        string.Equals(itemLayer, layer, StringComparison.OrdinalIgnoreCase))
                    .SelectMany(item => item.SuggestedRemappings)
                    .FirstOrDefault(item => !string.Equals(item.Category, "Ignore", StringComparison.OrdinalIgnoreCase));
                if (suggestion is null)
                    return [];
                (category, family) = (suggestion.Category, suggestion.Family);
            }

            proposals.Add(new McpMappingProposalInput(layer, category, family, levelName, null, true,
                DefaultProposalHeightMm, 0, "Confirmed by the user's guided answer."));
        }

        return proposals;
    }
}
