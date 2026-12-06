using Reviteer.Contracts;
using Reviteer.Enrichment.Features.ConversionSkills;
using Reviteer.Enrichment.Features.PreflightDiagnostics;

namespace Reviteer.Desktop.Features.AiProviders;

public sealed partial class GuidedQuestionService
{
    private async Task<GuidedIntentSnapshot> RunAsync(
        Intent intent,
        GuidedQuestionCommand payload,
        Action<GuidedIntentSnapshot> progress,
        CancellationToken token)
    {
        if (payload.Operation == "revalidate")
            return await RevalidateCurrentPreviewAsync(intent, progress, token).ConfigureAwait(false);
        lock (intent.Sync)
            intent.BuildScope = intent.Session.PartialExportProposed
                ? GuidedBuildScopeState.PartialExportProposed
                : GuidedBuildScopeState.FullBuildRequired;
        if (!IsCurrent(intent, payload.IntentId))
            return await PublishPreviewChangedAsync(intent, progress).ConfigureAwait(false);
        var locale = payload.Locale ?? intent.Locale;
        if (locale is not ("en" or "ar") || payload.Note is { Length: > 600 } || preview.Current is not { } current)
            return PublishState(intent, GuidedIntentState.Failed, GuidedIntentReason.InvalidProviderResponse,
                GuidedNextAction.Retry, progress, AiProviderErrorCode.ValidationError, retryable: false);
        lock (intent.Sync)
        {
            intent.Locale = locale;
            intent.BuildPlan = null;
            intent.SimplifiedRecovery = null;
        }

        if (intent.Session.RequiresAdvancedReview)
        {
            await CloseBudgetAsync(intent, token).ConfigureAwait(false);
            return PublishState(intent, GuidedIntentState.AdvancedRequired, intent.Session.AdvancedReviewReason,
                GuidedNextAction.ReviewInAdvanced, progress, AiProviderErrorCode.None, retryable: false);
        }

        if (intent.Session.GetAvailableQuestions().Count > 0)
            return PublishState(intent, GuidedIntentState.AwaitingAnswer, GuidedIntentReason.QuestionsAvailable,
                GuidedNextAction.AnswerQuestion, progress, AiProviderErrorCode.None, retryable: false);

        PublishState(intent, GuidedIntentState.Checking, GuidedIntentReason.None,
            GuidedNextAction.ContinueCheck, progress, AiProviderErrorCode.None, retryable: false);

        if (intent.Session.RequiresLocalRecoveryCheck || intent.Session.HasUnresolvedDecisions)
            return await ValidateCurrentBuildPlanAsync(intent, progress, token).ConfigureAwait(false);

        if (!(await readiness.CheckAsync(token).ConfigureAwait(false)).Ready)
            return PublishState(intent, GuidedIntentState.Retryable, GuidedIntentReason.ProviderFailure,
                GuidedNextAction.Retry, progress, AiProviderErrorCode.ValidationError, retryable: true);

        if (intent.Provider.ProviderKind == AiProviderKind.ManagedDeepSeek && intent.Budget?.Status == GuidedBudgetStatus.Refused)
            return PublishState(intent, GuidedIntentState.Retryable, GuidedIntentReason.BudgetExhausted,
                GuidedNextAction.Retry, progress, AiProviderErrorCode.QuotaExhausted, retryable: true);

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

        var evidence = groups.Take(31).Select((group, index) =>
        {
            var count = group.Count();
            var layerPart = !string.IsNullOrWhiteSpace(group.Key.CadLayer)
                ? $"CAD layer '{group.Key.CadLayer}'"
                : $"Source element ID '{group.Key.SourceElementId}'";
            var suggestedPart = string.IsNullOrWhiteSpace(group.Key.SuggestedCategory) ? "" : $", suggested: {group.Key.SuggestedCategory}";
            var fact = $"{layerPart} ({count} element{(count == 1 ? "" : "s")}{suggestedPart}) — {group.Key.ReasonCode}";
            if (fact.Length > 300) fact = fact[..300];
            return new ConversionEvidence($"preflight-{index + 1}", group.Key.Decision, fact);
        }).ToList();
        if (groups.Length > 31)
            evidence.Add(new ConversionEvidence("preflight-truncated", ConversionDecision.WallsAndFamilies,
                $"{groups.Length - 31} additional diagnostic groups are not included in the guided evidence summary."));

        if (evidence.Count == 0 && string.IsNullOrWhiteSpace(payload.Note) &&
            !intent.Session.HasVerificationPending && !intent.Session.HasQueuedQuestions &&
            intent.Session.GetQuestionRecords().Count == 0)
        {
            return await ValidateCurrentBuildPlanAsync(intent, progress, token).ConfigureAwait(false);
        }

        var request = preview.ActiveRequest;
        var mappingEvidence = await BuildGuidedMappingEvidenceAsync(current, request, token).ConfigureAwait(false);
        evidence.AddRange(mappingEvidence.Evidence);
        var approvedRules = await LoadApprovedRulesAsync(request.ProfilePath, token).ConfigureAwait(false);
        var levelNames = current.SemanticModel.Levels.Select(level => level.Name)
            .Where(name => !string.IsNullOrWhiteSpace(name)).Take(12).ToArray();
        var levelSummary = levelNames.Length > 0
            ? $"Levels ({levelNames.Length}): {string.Join(", ", levelNames)}"
            : $"Levels: {current.SemanticModel.Levels.Count}";
        var readScope = intent.FileScopeId is { } scopeId
            ? new McpReadScopeContext(scopeId, intent.PreviewRevision, levelSummary)
            : null;
        var context = new ConversionQuestionContext(
            locale,
            evidence,
            approvedRules,
            intent.Session,
            Progress: new QuestionProgress(() => PublishQuestionProgress(intent, progress)),
            MaxAttempts: AttemptLimit,
            UserNote: payload.Note?.Trim(),
            McpScope: readScope);
        var result = await orchestrator.ExecuteAsync(new AiOrchestrationRequest(
            intent.Id,
            intent.Provider.ProviderKind,
            intent.Provider.ProfileId,
            intent.Provider.ModelId,
            [],
            MaxOutputTokens: OutputLimit,
            ManagedSharingApproved: true,
            ConversionQuestions: context), token).ConfigureAwait(false);

        if (result.ManagedBudget is { } managedBudget)
            UpdateBudget(intent, managedBudget);

        if (!IsPreviewCurrent(intent))
            return await PublishPreviewChangedAsync(intent, progress).ConfigureAwait(false);

        if (token.IsCancellationRequested || result.ErrorCode == AiProviderErrorCode.Cancelled)
        {
            await CloseBudgetAsync(intent, CancellationToken.None).ConfigureAwait(false);
            lock (intent.Sync)
            {
                if (intent.State == GuidedIntentState.Cancelled && intent.Reason == GuidedIntentReason.Cancelled)
                    return Snapshot(intent.Id);
            }
            return PublishState(intent, GuidedIntentState.Cancelled, GuidedIntentReason.Cancelled,
                GuidedNextAction.None, progress, AiProviderErrorCode.Cancelled, retryable: false);
        }
        if (!result.Succeeded)
        {
            var retryable = IsRetryable(result.ErrorCode);
            return PublishState(intent, retryable ? GuidedIntentState.Retryable : GuidedIntentState.Failed,
                ReasonFor(result.ErrorCode), GuidedNextAction.Retry, progress, result.ErrorCode, retryable);
        }

        var available = intent.Session.GetAvailableQuestions();
        var unresolved = intent.Session.GetUnresolvedDecisions();
        if (intent.Session.RequiresAdvancedReview)
        {
            await CloseBudgetAsync(intent, token).ConfigureAwait(false);
            return PublishState(intent, GuidedIntentState.AdvancedRequired, intent.Session.AdvancedReviewReason,
                GuidedNextAction.ReviewInAdvanced, progress, AiProviderErrorCode.None, retryable: false);
        }
        if (available.Count > 0)
            return PublishState(intent, GuidedIntentState.AwaitingAnswer, GuidedIntentReason.QuestionsAvailable,
                GuidedNextAction.AnswerQuestion, progress, AiProviderErrorCode.None, retryable: false);

        if (intent.Session.RequiresLocalRecoveryCheck || unresolved.Count > 0)
            return await ValidateCurrentBuildPlanAsync(intent, progress, token).ConfigureAwait(false);

        return await ValidateCurrentBuildPlanAsync(intent, progress, token).ConfigureAwait(false);
    }

    private static void UpdateBudget(Intent intent, ManagedBudgetSummary summary)
    {
        lock (intent.Sync)
        {
            intent.Budget = ToGuidedBudget(summary.Reason is null, summary);
            intent.Sequence++;
        }
    }

}
