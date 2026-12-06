using Reviteer.Contracts;
using Reviteer.Desktop.Features.ConversionPipeline;
using Reviteer.Desktop.Features.ScopedMcp;
using Reviteer.Enrichment.Features.PreflightDiagnostics;

namespace Reviteer.Desktop.Features.AiProviders;

public sealed partial class GuidedQuestionService
{
    private async Task<GuidedIntentSnapshot> RevalidateCurrentPreviewAsync(
        Intent intent,
        Action<GuidedIntentSnapshot> progress,
        CancellationToken token)
    {
        if (intent.AcceptedBuildJobId is not null)
            return Snapshot(intent.Id);

        ConversionRequest request;
        ConversionPreview? current;
        long revision;
        try
        {
            (request, current, revision) = preview.CaptureActive();
            if (current is null || current.Fingerprint is not { } fingerprint || !SameGuidedRequest(intent.Request, request))
                return await PublishPreviewChangedAsync(intent, progress).ConfigureAwait(false);

            var fileScopeId = scopeRegistry?.AuthorizeFileScope(request, intent.Id).FileScopeId ?? intent.FileScopeId;
            lock (intent.Sync)
            {
                intent.Request = request;
                intent.Fingerprint = fingerprint;
                intent.PreviewRevision = revision;
                intent.FileScopeId = fileScopeId;
                intent.BuildPlan = null;
                intent.SimplifiedRecovery = null;
            }
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or IOException
            or UnauthorizedAccessException or McpToolException)
        {
            return await PublishPreviewChangedAsync(intent, progress).ConfigureAwait(false);
        }

        var preflightEvidence = BuildGuidedPreflightEvidence(current!);
        var mappingEvidence = await BuildGuidedMappingEvidenceAsync(current!, request, token).ConfigureAwait(false);
        if (preview.CurrentRevision != revision ||
            !string.Equals(preview.Current?.Fingerprint, current!.Fingerprint, StringComparison.Ordinal))
            return await PublishPreviewChangedAsync(intent, progress).ConfigureAwait(false);
        intent.Session.ReconcileLocalEvidence(
            preflightEvidence.Select(item => item.Evidence.Id).Concat(mappingEvidence.Evidence.Select(item => item.Id))
                .ToHashSet(StringComparer.Ordinal),
            mappingEvidence.VerifiedProfileEvidenceIds,
            mappingEvidence.OverriddenProfileEvidenceIds);

        PublishState(intent, GuidedIntentState.Checking, GuidedIntentReason.None,
            GuidedNextAction.ContinueCheck, progress, AiProviderErrorCode.None, retryable: false);
        if (intent.Session.RequiresAdvancedReview)
        {
            await CloseBudgetAsync(intent, token).ConfigureAwait(false);
            return PublishState(intent, GuidedIntentState.AdvancedRequired, intent.Session.AdvancedReviewReason,
                GuidedNextAction.ReviewInAdvanced, progress, AiProviderErrorCode.None, retryable: false);
        }
        if (intent.Session.GetAvailableQuestions().Count > 0)
            return PublishState(intent, GuidedIntentState.AwaitingAnswer, GuidedIntentReason.QuestionsAvailable,
                GuidedNextAction.AnswerQuestion, progress, AiProviderErrorCode.None, retryable: false);

        return await ValidateCurrentBuildPlanAsync(intent, progress, token).ConfigureAwait(false);
    }

    private static bool SameGuidedRequest(ConversionRequest left, ConversionRequest right) =>
        left.CadPaths.Count == right.CadPaths.Count &&
        left.CadPaths.Zip(right.CadPaths).All(pair => SameLocalPath(pair.First, pair.Second)) &&
        SameLocalPath(left.ProfilePath, right.ProfilePath) &&
        SameLocalPath(left.TemplatePath, right.TemplatePath) &&
        SameLocalPath(left.OutputPath, right.OutputPath);

    private static bool SameLocalPath(string? left, string? right)
    {
        if (left is null || right is null)
            return left is null && right is null;
        return string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), StringComparison.OrdinalIgnoreCase);
    }

    private static GuidedSimplifiedRecovery CreatePreviewChangedRecovery(Intent intent) => new(
        intent.Session.QuestionLimitReached || intent.Session.QuestionLimitExceeded,
        intent.Session.FullBuildRequired,
        intent.BuildScope,
        new(GuidedRecoveryBlockerKind.PreviewChanged, null, [], null, null, GuidedRecoveryAction.RecheckDrawing),
        null);

    private static GuidedRecoveryBlocker CreateFirstRecoveryBlocker(
        Intent intent,
        ConversionPreview current,
        IReadOnlyList<GuidedPreflightEvidence> preflightEvidence,
        GuidedMappingEvidence mappingEvidence,
        int buildableGeometryCount,
        bool fullBuildBlocked,
        GuidedIntentReason reason)
    {
        var layerByElementId = current.RawCadGraph.Entities
            .Where(entity => !string.IsNullOrWhiteSpace(entity.Id) && !string.IsNullOrWhiteSpace(entity.Layer))
            .GroupBy(entity => entity.Id, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First().Layer, StringComparer.Ordinal);
        var unresolved = intent.Session.GetUnresolvedDecisions();
        var verification = unresolved.FirstOrDefault(item => item.Status == GuidedDecisionStatus.VerificationPending);
        var mappingReview = unresolved.FirstOrDefault(item => item.Status == GuidedDecisionStatus.LocalReviewRequired);
        var selectedQuestionId = verification?.QuestionId ?? mappingReview?.QuestionId;
        var selectedQuestion = selectedQuestionId is null
            ? null
            : intent.Session.GetQuestionRecords().FirstOrDefault(item => item.Question.Id == selectedQuestionId);
        var verificationTask = selectedQuestion?.Question.Options
            .FirstOrDefault(option => option.Id == selectedQuestion.ChosenOptionId)?.VerificationTask;
        var focusedEvidenceIds = selectedQuestion?.Question.EvidenceIds.ToHashSet(StringComparer.Ordinal)
            ?? new HashSet<string>(StringComparer.Ordinal);
        var hasFocusedEvidence = focusedEvidenceIds.Count > 0;
        var focusedSourceIds = preflightEvidence
            .Where(item => focusedEvidenceIds.Contains(item.Evidence.Id))
            .SelectMany(item => item.SourceElementIds)
            .Concat(focusedEvidenceIds.Where(mappingEvidence.SourceElementIdsByEvidenceId.ContainsKey)
                .SelectMany(id => mappingEvidence.SourceElementIdsByEvidenceId[id]))
            .ToHashSet(StringComparer.Ordinal);
        var focusedProfileLayer = focusedEvidenceIds
            .Select(id => mappingEvidence.ProfileLayerByEvidenceId.GetValueOrDefault(id))
            .FirstOrDefault(layer => !string.IsNullOrWhiteSpace(layer));

        var diagnostics = current.Diagnostics
            .Where(item => item.Severity == PreflightSeverity.Amber &&
                item.ReasonCode != PreflightReasonCodes.FallbackFamily)
            .Where(item => selectedQuestion is null || !hasFocusedEvidence || focusedSourceIds.Contains(item.ElementId))
            .Where(item => fullBuildBlocked || !IsIgnoredDiagnostic(item) || buildableGeometryCount == 0)
            .OrderBy(item => item.ReasonCode, StringComparer.Ordinal)
            .ThenBy(item => layerByElementId.GetValueOrDefault(item.ElementId), StringComparer.Ordinal)
            .ThenBy(item => item.ElementId, StringComparer.Ordinal)
            .ToArray();
        var diagnostic = diagnostics.FirstOrDefault();
        var layerName = diagnostic is not null && layerByElementId.TryGetValue(diagnostic.ElementId, out var actualLayer)
            ? actualLayer
            : focusedProfileLayer;
        var sourceElementIds = hasFocusedEvidence
            ? focusedSourceIds.Order(StringComparer.Ordinal).ToArray()
            : diagnostic is null || string.IsNullOrWhiteSpace(diagnostic.ElementId)
                ? Array.Empty<string>()
                : [diagnostic.ElementId];
        var suggestedCategory = diagnostic?.SuggestedRemappings.FirstOrDefault()?.Category;

        if (verification is not null)
        {
            return new(GuidedRecoveryBlockerKind.VerificationPending, layerName, sourceElementIds,
                suggestedCategory, verificationTask, GuidedRecoveryAction.ProvideVerifiedInformation);
        }
        if (mappingReview is not null)
        {
            return new(GuidedRecoveryBlockerKind.MappingReview, layerName, sourceElementIds,
                suggestedCategory, null, GuidedRecoveryAction.ConfirmMapping);
        }
        if (diagnostic is not null)
        {
            var excluded = fullBuildBlocked && IsIgnoredDiagnostic(diagnostic);
            var missingMapping = diagnostic.ReasonCode == PreflightReasonCodes.UnmappedLayer;
            var kind = excluded
                ? GuidedRecoveryBlockerKind.ExcludedContent
                : missingMapping ? GuidedRecoveryBlockerKind.MissingMapping : GuidedRecoveryBlockerKind.MissingEvidence;
            var action = missingMapping || excluded
                ? GuidedRecoveryAction.ConfirmMapping
                : GuidedRecoveryAction.ProvideVerifiedInformation;
            return new(kind, layerName, sourceElementIds, suggestedCategory, null, action);
        }

        var fallbackKind = reason == GuidedIntentReason.PreviewChanged
            ? GuidedRecoveryBlockerKind.PreviewChanged
            : buildableGeometryCount == 0
                ? GuidedRecoveryBlockerKind.NoBuildableGeometry
                : GuidedRecoveryBlockerKind.BuildPlanUnavailable;
        return new(fallbackKind, null, [], null, null, GuidedRecoveryAction.RecheckDrawing);
    }

    private static GuidedPartialExportProposal CreatePartialExportProposal(
        ConversionPreview current,
        PreflightSnapshotPayload preflight,
        GuidedMappingEvidence mappingEvidence,
        LocalBuildReview review)
    {
        var layerByElementId = current.RawCadGraph.Entities
            .Where(entity => !string.IsNullOrWhiteSpace(entity.Id) && !string.IsNullOrWhiteSpace(entity.Layer))
            .GroupBy(entity => entity.Id, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First().Layer, StringComparer.Ordinal);
        var includedElementIds = GetBuildElementSources(current)
            .SelectMany(item => item.SourceElementIds)
            .ToHashSet(StringComparer.Ordinal);
        var excludedEntities = current.RawCadGraph.Entities
            .Where(entity => !includedElementIds.Contains(entity.Id))
            .GroupBy(entity => entity.Id, StringComparer.Ordinal)
            .Select(group => group.First())
            .ToArray();
        var excludedElementCount = excludedEntities.Length;
        var excludedLayers = preflight.ExcludedSummary.Layers
            .Concat(excludedEntities.Select(item => layerByElementId.GetValueOrDefault(item.Id)).OfType<string>())
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();

        return new(
            review.Revision,
            preflight.BuildSummary.BuildableGeometryCount,
            mappingEvidence.BuiltCategories,
            excludedElementCount,
            excludedLayers,
            review.HasPartialContent,
            RequiresExplicitApproval: true,
            Approved: review.PartialExportApproved);
    }

    private static bool IsIgnoredDiagnostic(PreflightDiagnostic diagnostic) =>
        diagnostic.SuggestedRemappings.Count > 0 &&
        string.Equals(diagnostic.SuggestedRemappings[0].Category, "Ignore", StringComparison.OrdinalIgnoreCase);
}
