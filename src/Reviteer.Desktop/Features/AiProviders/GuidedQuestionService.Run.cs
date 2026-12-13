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
        CancellationToken token,
        bool forceAiTurn = false)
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
        var noteLimit = payload.AnswerText is null && !forceAiTurn ? 600 : ConversionQuestionContext.FollowUpNoteLimit;
        if (locale is not ("en" or "ar") || payload.Note is { Length: > 0 } note && note.Length > noteLimit || preview.Current is not { } current)
            return PublishState(intent, GuidedIntentState.Failed, GuidedIntentReason.InvalidProviderResponse,
                GuidedNextAction.Retry, progress, AiProviderErrorCode.ValidationError, retryable: false);
        lock (intent.Sync)
        {
            intent.Locale = locale;
            intent.BuildPlan = null;
            intent.PlanSummary = null;
            intent.SummarySignature = null;
            intent.SimplifiedRecovery = null;
        }


        // A note typed mid-review (or a free-text answer) is an instruction turn: the model is asked again with the
        // note plus the existing answers instead of the note being dropped (REG-08).
        var followUp = forceAiTurn || !string.IsNullOrWhiteSpace(payload.Note) && intent.Session.GetQuestionRecords().Count > 0 &&
            (payload.Operation == "run" || payload.AnswerText is not null);
        // Once the question limit is reached the AI gets one automatic follow-up turn to propose mappings for the
        // leftovers itself, so the user only approves the resulting summary (GUIDE-04).
        var turnNote = payload.Note;
        if (!followUp && !forceAiTurn && payload.Operation is "run" or "answer" && payload.AnswerText is null && string.IsNullOrWhiteSpace(turnNote) &&
            intent.Session.QuestionLimitReached && intent.Session.GetAvailableQuestions().Count == 0 &&
            !intent.Session.HasVerificationPending && !intent.LeftoverTurnDone)
        {
            intent.LeftoverTurnDone = true;
            turnNote = locale == "ar"
                ? "تم بلوغ حد الأسئلة. اقترح بنفسك تعيينًا لكل طبقة متبقية غير محسومة باستخدام أداة اقتراح التعيين. لا تطرح أسئلة أخرى."
                : "The question limit is reached. Propose a mapping yourself for every remaining unresolved layer using the mapping proposal tool. Do not ask more questions.";
            followUp = true;
        }
        if (!followUp && intent.Session.GetAvailableQuestions().Count > 0)
            return PublishState(intent, GuidedIntentState.AwaitingAnswer, GuidedIntentReason.QuestionsAvailable,
                GuidedNextAction.AnswerQuestion, progress, AiProviderErrorCode.None, retryable: false);

        PublishState(intent, GuidedIntentState.Checking, GuidedIntentReason.None,
            GuidedNextAction.ContinueCheck, progress, AiProviderErrorCode.None, retryable: false);

        if (!followUp && (intent.Session.RequiresLocalRecoveryCheck || intent.Session.QuestionLimitReached))
            return await ValidateCurrentBuildPlanAsync(intent, progress, token).ConfigureAwait(false);

        if (!(await readiness.CheckAsync(token).ConfigureAwait(false)).Ready)
            return PublishState(intent, GuidedIntentState.Retryable, GuidedIntentReason.ProviderFailure,
                GuidedNextAction.Retry, progress, AiProviderErrorCode.ValidationError, retryable: true);

        if (intent.Provider.ProviderKind == AiProviderKind.ManagedDeepSeek && intent.Budget?.Status == GuidedBudgetStatus.Refused)
            return PublishState(intent, GuidedIntentState.Retryable, GuidedIntentReason.BudgetExhausted,
                GuidedNextAction.Retry, progress, AiProviderErrorCode.QuotaExhausted, retryable: true);

        var preflightEvidence = BuildGuidedPreflightEvidence(current);
        var evidence = preflightEvidence.Select(item => item.Evidence).ToList();

        if (preflightEvidence.All(item => item.LowPriority) && string.IsNullOrWhiteSpace(turnNote) &&
            !intent.Session.HasVerificationPending && !intent.Session.HasQueuedQuestions &&
            intent.Session.GetQuestionRecords().Count == 0)
        {
            return await ValidateCurrentBuildPlanAsync(intent, progress, token).ConfigureAwait(false);
        }

        var request = preview.ActiveRequest;
        var mappingEvidence = await BuildGuidedMappingEvidenceAsync(current, request, token).ConfigureAwait(false);
        evidence.AddRange(mappingEvidence.Evidence);
        evidence.AddRange(BuildLayerRawEvidence(current));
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
            ConversionQuestionContext.CapEvidence(evidence),
            approvedRules,
            intent.Session,
            Progress: new QuestionProgress(() => PublishQuestionProgress(intent, progress)),
            MaxAttempts: AttemptLimit,
            UserNote: turnNote?.Trim(),
            McpScope: readScope,
            Proposals: new MappingProposalCollector(),
            MaxToolRounds: forceAiTurn ? AutoResolveToolRounds : null);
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

        BindMappingPlan(intent, context.Proposals);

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
        // An AI miss (bad reply, tool loop, attempt cap) must not strand the user: keep any questions already accepted and
        // fall through to the deterministic plan. Only transport, auth and budget errors stop the chat for a retry.
        if (!result.Succeeded && !IsAiSideFailure(result.ErrorCode))
        {
            var retryable = IsRetryable(result.ErrorCode);
            // Release the reservation on failure; the retry reserves again under a fresh gateway job id.
            await CloseBudgetAsync(intent, CancellationToken.None).ConfigureAwait(false);
            return PublishState(intent, retryable ? GuidedIntentState.Retryable : GuidedIntentState.Failed,
                ReasonFor(result.ErrorCode), GuidedNextAction.Retry, progress, result.ErrorCode, retryable,
                BoundedDetail(result.ErrorMessage));
        }

        var applied = await ApplyAiMappingPlanAsync(intent, token).ConfigureAwait(false);
        var available = intent.Session.GetAvailableQuestions();
        if (applied)
        {
            lock (intent.Sync)
                intent.AutoResolveApplied = true;
            if (available.Count == 0)
                return await RevalidateCurrentPreviewAsync(intent, progress, token).ConfigureAwait(false);
            // Our own apply rebuilt the preview: follow it so answering the open questions is not seen as a stale drawing.
            AdoptCurrentPreview(intent);
        }
        if (available.Count > 0)
            return PublishState(intent, GuidedIntentState.AwaitingAnswer, GuidedIntentReason.QuestionsAvailable,
                GuidedNextAction.AnswerQuestion, progress, AiProviderErrorCode.None, retryable: false);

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
