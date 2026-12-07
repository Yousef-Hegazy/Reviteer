using Reviteer.Contracts;

namespace Reviteer.Desktop.Features.AiProviders;

/// <summary>Retains bounded question and decision state for one conversion intent.</summary>
public sealed partial class ConversionQuestionSession
{
    internal const int ProtocolVersion = 1;
    internal const int QuestionLimit = 10;
    private string? jobId;
    private bool questionLimitExceeded;
    private bool fullBuildRequired = true;
    private bool hasWaitedForFullBuild;
    private bool partialExportProposed;
    private bool hasLocallyVerifiedInformation;

    private readonly object sync = new();
    private readonly Dictionary<string, ConversionQuestion> questions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> questionByDecisionId = new(StringComparer.Ordinal);
    private readonly Dictionary<string, GuidedDecisionStatus> statuses = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> selectedOptions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> answers = new(StringComparer.Ordinal);
    private readonly HashSet<string> requiresRevalidation = new(StringComparer.Ordinal);
    private readonly HashSet<string> assumptions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> applyFailures = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> answerTexts = new(StringComparer.Ordinal);

    public bool HasVerificationPending
    {
        get { lock (sync) return statuses.ContainsValue(GuidedDecisionStatus.VerificationPending); }
    }

    /// <summary>The host proposes a partial export itself when only unbuildable content remains.</summary>
    internal void ProposePartialExport()
    {
        lock (sync)
        {
            fullBuildRequired = false;
            partialExportProposed = true;
        }
    }

    internal bool FullBuildRequired
    {
        get { lock (sync) return fullBuildRequired; }
    }

    internal bool HasWaitedForFullBuild
    {
        get { lock (sync) return hasWaitedForFullBuild; }
    }

    internal bool PartialExportProposed
    {
        get { lock (sync) return partialExportProposed; }
    }

    internal bool RequiresLocalRecoveryCheck
    {
        get
        {
            lock (sync)
                return questionByDecisionId.Count >= QuestionLimit || hasWaitedForFullBuild ||
                    statuses.ContainsValue(GuidedDecisionStatus.VerificationPending) ||
                    questions.Values.Any(question => statuses[question.Id] == GuidedDecisionStatus.LocalReviewRequired &&
                        selectedOptions.TryGetValue(question.Id, out var selectedOptionId) &&
                        question.Options.FirstOrDefault(option => option.Id == selectedOptionId)?.Effect is
                            GuidedQuestionOptionEffect.ChangeMapping or GuidedQuestionOptionEffect.Exclude) ||
                    partialExportProposed || hasLocallyVerifiedInformation;
        }
    }

    public bool HasUnresolvedDecisions
    {
        get { lock (sync) return questions.Values.Select(ToRecord).Any(record => !IsSettledOrParked(record)); }
    }

    /// <summary>Decisions the user deferred; they are defaulted inside Simplified with a visible note.</summary>
    public int ParkedDecisionCount
    {
        get { lock (sync) return statuses.Values.Count(status => status == GuidedDecisionStatus.Deferred); }
    }

    private bool IsSettledOrParked(GuidedQuestionRecord record)
    {
        if (record.Status is GuidedDecisionStatus.Resolved or GuidedDecisionStatus.Deferred)
            return true;
        // A question blocked only because its prerequisite was parked is parked with it.
        return record.Status == GuidedDecisionStatus.Blocked && record.Question.DependencyIds.Any(id =>
            questionByDecisionId.TryGetValue(id, out var dependencyId) &&
            statuses.TryGetValue(dependencyId, out var dependencyStatus) && dependencyStatus == GuidedDecisionStatus.Deferred);
    }

    internal bool QuestionLimitExceeded
    {
        get { lock (sync) return questionLimitExceeded; }
    }

    public IReadOnlyDictionary<string, string> GetAnswers()
    {
        lock (sync) return new Dictionary<string, string>(answers, StringComparer.Ordinal);
    }

    public IReadOnlyList<ConversionQuestion> GetHistory()
    {
        lock (sync) return questions.Values.OrderBy(question => question.Order).ToArray();
    }

    public IReadOnlyList<GuidedQuestionRecord> GetQuestionRecords()
    {
        lock (sync) return questions.Values.OrderBy(question => question.Order).Select(ToRecord).ToArray();
    }

    public IReadOnlyList<GuidedUnresolvedDecision> GetUnresolvedDecisions()
    {
        lock (sync)
        {
            return questions.Values.OrderBy(question => question.Order)
                .Select(ToRecord)
                .Where(question => !IsSettledOrParked(question))
                .Select(question => new GuidedUnresolvedDecision(
                    question.DecisionId,
                    question.Question.Id,
                    question.Status,
                    question.Status switch
                    {
                        GuidedDecisionStatus.VerificationPending => GuidedIntentReason.VerificationRequired,
                        GuidedDecisionStatus.LocalReviewRequired => GuidedIntentReason.MappingReviewRequired,
                        GuidedDecisionStatus.Deferred => GuidedIntentReason.DecisionDeferred,
                        _ => GuidedIntentReason.EvidenceRequired
                    }))
                .ToArray();
        }
    }

    internal int CountUnverifiedExistingMappingAnswers(IReadOnlySet<string> verifiedProfileEvidenceIds)
    {
        lock (sync)
        {
            return questions.Values.Count(question =>
                statuses[question.Id] == GuidedDecisionStatus.Resolved &&
                selectedOptions.TryGetValue(question.Id, out var optionId) &&
                question.Options.FirstOrDefault(option => option.Id == optionId) is
                { Effect: GuidedQuestionOptionEffect.KeepExistingMapping } &&
                !question.EvidenceIds.Any(verifiedProfileEvidenceIds.Contains));
        }
    }

    internal IReadOnlyList<ConversionQuestion> GetAvailableQuestions()
    {
        lock (sync)
        {
            return questions.Values.Where(question =>
                    statuses[question.Id] == GuidedDecisionStatus.Open &&
                    !requiresRevalidation.Contains(question.Id) &&
                    DependenciesResolved(question))
                .OrderBy(question => question.Order)
                .ToArray();
        }
    }

    internal bool HasQueuedQuestions
    {
        get { lock (sync) return questions.Values.Select(ToRecord).Any(record => !IsSettledOrParked(record)) || requiresRevalidation.Count > 0; }
    }

    internal bool TryBind(string intentId)
    {
        lock (sync)
        {
            jobId ??= intentId;
            return jobId == intentId;
        }
    }

    internal bool QuestionLimitReached
    {
        get { lock (sync) return questionByDecisionId.Count >= QuestionLimit; }
    }

    public bool Answer(string questionId, string optionId) => TryAnswer(questionId, optionId, null, out _);

    public bool Answer(string questionId, string optionId, long? cardRevision) => TryAnswer(questionId, optionId, cardRevision, out _);

    internal bool TryAnswer(string questionId, string optionId, long? cardRevision, out bool changed) =>
        TryAnswer(questionId, optionId, cardRevision, out changed, out _);

    /// <summary>Answers a question; a refusal says exactly why (GUIDE-02).</summary>
    internal bool TryAnswer(string questionId, string optionId, long? cardRevision, out bool changed, out GuidedIntentReason rejection)
    {
        lock (sync)
        {
            changed = false;
            rejection = GuidedIntentReason.None;
            if (!questions.TryGetValue(questionId, out var question))
            {
                rejection = GuidedIntentReason.AnswerQuestionUnknown;
                return false;
            }
            if (cardRevision.HasValue && cardRevision.Value != question.CardRevision)
            {
                rejection = GuidedIntentReason.AnswerCardOutdated;
                return false;
            }
            if (requiresRevalidation.Contains(questionId) || !DependenciesResolved(question))
            {
                rejection = GuidedIntentReason.AnswerNotReady;
                return false;
            }
            if (question.Options.FirstOrDefault(option => option.Id == optionId) is not { } selected)
            {
                rejection = GuidedIntentReason.AnswerOptionUnknown;
                return false;
            }

            var currentStatus = statuses[questionId];
            if (applyFailures.Remove(questionId) && currentStatus == GuidedDecisionStatus.LocalReviewRequired)
            {
                // A failed apply is retried or answered differently: reopen the decision (REG-19).
                currentStatus = GuidedDecisionStatus.Open;
                statuses[questionId] = currentStatus;
                selectedOptions.Remove(questionId);
                answerTexts.Remove(questionId);
            }
            if (selectedOptions.TryGetValue(questionId, out var priorOption) && priorOption == optionId)
                return true;
            if (currentStatus != GuidedDecisionStatus.Open)
            {
                rejection = GuidedIntentReason.AnswerAlreadyDecided;
                return false;
            }

            selectedOptions[questionId] = optionId;
            answers[question.DecisionId!] = optionId;
            statuses[questionId] = selected.Action switch
            {
                GuidedQuestionAction.Verify => GuidedDecisionStatus.VerificationPending,
                GuidedQuestionAction.Wait or GuidedQuestionAction.ProposePartialExport => GuidedDecisionStatus.Resolved,
                GuidedQuestionAction.Defer => GuidedDecisionStatus.Deferred,
                _ => GuidedDecisionStatus.Resolved
            };

            if (selected.Action == GuidedQuestionAction.Wait)
            {
                fullBuildRequired = true;
                hasWaitedForFullBuild = true;
                partialExportProposed = false;
            }
            else if (selected.Action == GuidedQuestionAction.ProposePartialExport)
            {
                fullBuildRequired = false;
                partialExportProposed = true;
            }
            else if (selected.Action == GuidedQuestionAction.Defer)
            {
                // "Decide later" stays inside Simplified as a visible assumption (GUIDE-03).
                assumptions.Add(questionId);
            }

            if (selected.Action == GuidedQuestionAction.Resolve && selected.Effect is
                GuidedQuestionOptionEffect.ChangeMapping or GuidedQuestionOptionEffect.Exclude)
            {
                statuses[questionId] = GuidedDecisionStatus.LocalReviewRequired;
            }
            else if (selected.Action == GuidedQuestionAction.Resolve && selected.Effect == GuidedQuestionOptionEffect.Unverified)
            {
                // Nothing to apply or verify: the choice is recorded as a visible assumption (REG-18).
                assumptions.Add(questionId);
            }

            if (selected.Action == GuidedQuestionAction.Resolve)
            {
                foreach (var dependent in questions.Values.Where(item => item.DependencyIds.Contains(question.DecisionId, StringComparer.Ordinal)))
                {
                    requiresRevalidation.Add(dependent.Id);
                    if (statuses[dependent.Id] == GuidedDecisionStatus.Open)
                        statuses[dependent.Id] = GuidedDecisionStatus.Blocked;
                    else if (selectedOptions.ContainsKey(dependent.Id) && statuses[dependent.Id] == GuidedDecisionStatus.Resolved)
                        statuses[dependent.Id] = GuidedDecisionStatus.LocalReviewRequired;
                }
            }

            if (assumptions.Contains(questionId))
                ReopenEligibleDependents();

            changed = true;
            return true;
        }
    }

    private bool DependenciesResolved(ConversionQuestion question) =>
        question.DependencyIds.All(id => questionByDecisionId.TryGetValue(id, out var dependencyId) &&
            statuses.TryGetValue(dependencyId, out var status) && status == GuidedDecisionStatus.Resolved);

    private GuidedQuestionRecord ToRecord(ConversionQuestion question)
    {
        var status = statuses[question.Id];
        if (status == GuidedDecisionStatus.Open && !DependenciesResolved(question))
            status = GuidedDecisionStatus.Blocked;
        return new GuidedQuestionRecord(
            question,
            question.DecisionId!,
            question.CardRevision,
            status,
            selectedOptions.GetValueOrDefault(question.Id),
            applyFailures.GetValueOrDefault(question.Id),
            assumptions.Contains(question.Id),
            answerTexts.GetValueOrDefault(question.Id));
    }
}
