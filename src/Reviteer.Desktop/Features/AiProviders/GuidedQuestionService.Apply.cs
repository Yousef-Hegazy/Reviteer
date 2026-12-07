using Reviteer.Contracts;
using Reviteer.Desktop.Features.ConversionPipeline;
using Reviteer.Desktop.Features.ScopedMcp;
using Reviteer.Enrichment.Features.PreflightDiagnostics;

namespace Reviteer.Desktop.Features.AiProviders;

public sealed partial class GuidedQuestionService
{
    private const double DefaultProposalHeightMm = 3000;

    internal const string NoMappingTargetReason = "NoMappingTarget";
    internal const string ApplyRejectedReason = "ApplyRejected";
    internal const string UnsupportedTargetReason = "UnsupportedTarget";

    /// <summary>
    /// Applies the mapping effect of an accepted answer (change mapping / exclude) through the local build
    /// authority. Answering is the user's confirmation. <c>Changed</c> means the preview changed and must be
    /// revalidated; <c>FailureReason</c> is surfaced in the snapshot so the user can retry or answer differently.
    /// </summary>
    private async Task<(bool Changed, string? FailureReason)> ApplyAnswerOverrideAsync(Intent intent, string questionId, CancellationToken token)
    {
        if (localBuildAuthority is null || intent.Session.GetPendingOverride(questionId) is not { } pending)
            return (false, null);

        ConversionRequest request;
        ConversionPreview? current;
        long revision;
        try
        {
            (request, current, revision) = preview.CaptureActive();
        }
        catch (InvalidOperationException)
        {
            return (false, null);
        }
        if (current?.Fingerprint is not { } fingerprint || revision != intent.PreviewRevision ||
            !string.Equals(fingerprint, intent.Fingerprint, StringComparison.Ordinal))
        {
            return (false, null);
        }

        var mappingEvidence = await BuildGuidedMappingEvidenceAsync(current, request, token).ConfigureAwait(false);
        var bindings = await LoadFamilyBindingsAsync(request.ProfilePath, token).ConfigureAwait(false);
        var proposals = BuildAnswerProposals(current, pending.Question, pending.Option, mappingEvidence, bindings);
        if (proposals.Count == 0)
        {
            var reason = pending.Option.TargetDisposition is not null && pending.Option.TargetCategory is null
                ? UnsupportedTargetReason
                : NoMappingTargetReason;
            intent.Session.MarkApplyFailed(questionId, reason);
            return (false, reason);
        }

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
            intent.Session.MarkApplyFailed(questionId, ApplyRejectedReason);
            return (false, ApplyRejectedReason);
        }

        intent.Session.MarkOverrideApplied(questionId);
        return (true, null);
    }

    public sealed record FamilyBindingSet(IReadOnlyDictionary<string, string> Bindings, string? FallbackFamily)
    {
        public static readonly FamilyBindingSet Empty = new(new Dictionary<string, string>(), null);

        /// <summary>The profile's family for a category (singular/plural keys tolerated), or null when none is bound.</summary>
        public string? For(string category) =>
            Bindings.FirstOrDefault(pair => string.Equals(pair.Key, category, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(pair.Key, category + "s", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(pair.Key + "s", category, StringComparison.OrdinalIgnoreCase)).Value;

        public bool IsKnown(string family) =>
            string.Equals(family, FallbackFamily, StringComparison.OrdinalIgnoreCase) ||
            Bindings.Values.Any(value => string.Equals(value, family, StringComparison.OrdinalIgnoreCase));
    }

    private async Task<FamilyBindingSet> LoadFamilyBindingsAsync(string? profilePath, CancellationToken token)
    {
        if (profileLoader is null || string.IsNullOrWhiteSpace(profilePath) || !File.Exists(profilePath))
            return FamilyBindingSet.Empty;
        try
        {
            await using var stream = new FileStream(profilePath, FileMode.Open, FileAccess.Read, FileShare.Read, 4096,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            var profile = await profileLoader.LoadAsync(stream, token).ConfigureAwait(false);
            return new FamilyBindingSet(profile.FamilyBindings, profile.FallbackFamily);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is System.Text.Json.JsonException or IOException or UnauthorizedAccessException
            or ArgumentException or InvalidOperationException)
        {
            return FamilyBindingSet.Empty;
        }
    }

    /// <summary>The chosen option's target wins over a preflight suggestion; the family always comes from the profile's bindings (REG-04/05).</summary>
    public static (string Category, string Family)? ResolveTarget(
        ConversionQuestionOption option, string? suggestedCategory, string? suggestedFamily, FamilyBindingSet bindings)
    {
        var explicitCategory = option.TargetCategory ?? CategoryForDisposition(option.TargetDisposition);
        var category = explicitCategory ?? suggestedCategory;
        if (category is null)
            return null;
        var family = option.TargetFamily is { } named && bindings.IsKnown(named) ? named
            : bindings.For(category)
            ?? (explicitCategory is null ? suggestedFamily : null)
            ?? option.TargetFamily
            ?? (explicitCategory is not null ? bindings.FallbackFamily ?? DefaultFamilyFor(category) : null);
        return string.IsNullOrWhiteSpace(family) ? null : (category, family);
    }

    /// <summary>Inverse of the text extractor's category-to-disposition mapping; ReferenceOnly has no category.</summary>
    private static string? CategoryForDisposition(string? disposition) => disposition?.Trim().ToLowerInvariant() switch
    {
        "roomlabel" => "Rooms",
        "exporttextnote" => "TextNotes",
        "heightannotation" => "HeightAnnotations",
        "ignore" => "Ignore",
        _ => null
    };

    private static string? DefaultFamilyFor(string category) => category switch
    {
        "Rooms" => "Room",
        "TextNotes" => "Text Note",
        "HeightAnnotations" => "Height Annotation",
        "Ignore" => "Excluded",
        _ => null
    };

    private static IReadOnlyList<McpMappingProposalInput> BuildAnswerProposals(
        ConversionPreview current,
        ConversionQuestion question,
        ConversionQuestionOption option,
        GuidedMappingEvidence mappingEvidence,
        FamilyBindingSet bindings)
    {
        var effect = option.Effect;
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
                // The chosen option's own target wins; otherwise only a concrete preflight suggestion is applied.
                // The family always comes from the profile's bindings, never a free guess (REG-04/05).
                var suggestion = current.Diagnostics
                    .Where(item => layerByElementId.GetValueOrDefault(item.ElementId) is { } itemLayer &&
                        string.Equals(itemLayer, layer, StringComparison.OrdinalIgnoreCase))
                    .SelectMany(item => item.SuggestedRemappings)
                    .FirstOrDefault(item => !string.Equals(item.Category, "Ignore", StringComparison.OrdinalIgnoreCase));
                if (ResolveTarget(option, suggestion?.Category, suggestion?.Family, bindings) is not { } target)
                    return [];
                (category, family) = target;
            }

            proposals.Add(new McpMappingProposalInput(layer, category, family, levelName, null, true,
                DefaultProposalHeightMm, 0, "Confirmed by the user's guided answer."));
        }

        return proposals;
    }
}
