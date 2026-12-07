using Reviteer.Contracts;

namespace Reviteer.Desktop.Features.AiProviders;

public sealed partial class ConversionQuestionSession
{
    private readonly Dictionary<string, string> localVerificationEvidence = new(StringComparer.Ordinal);

    public bool TryCompleteLocalEvidence(string questionId, string optionId, long cardRevision, string? evidence)
    {
        // The note is optional: confirming a pending "I will verify" decision without one records a plain
        // local confirmation so the decision cannot stay pending forever (FLOW-11).
        var hasNote = !string.IsNullOrWhiteSpace(evidence);
        var note = hasNote ? evidence!.Trim() : "Confirmed locally without a note.";
        if (note.Length > 600)
            return false;

        lock (sync)
        {
            if (!questions.TryGetValue(questionId, out var question) || question.CardRevision != cardRevision ||
                !selectedOptions.TryGetValue(questionId, out var selectedOption) || selectedOption != optionId ||
                statuses[questionId] is not (GuidedDecisionStatus.VerificationPending or GuidedDecisionStatus.LocalReviewRequired) ||
                (!hasNote && statuses[questionId] != GuidedDecisionStatus.VerificationPending))
            {
                return false;
            }

            localVerificationEvidence[questionId] = note;
            statuses[questionId] = GuidedDecisionStatus.Resolved;
            hasLocallyVerifiedInformation = true;
            ReopenEligibleDependents();
            return true;
        }
    }

    private readonly HashSet<string> appliedOverrideQuestions = new(StringComparer.Ordinal);

    /// <summary>The mapping effect of the chosen option when it still needs a local override applied.</summary>
    public (ConversionQuestion Question, ConversionQuestionOption Option)? GetPendingOverride(string questionId)
    {
        lock (sync)
        {
            if (!questions.TryGetValue(questionId, out var question) ||
                statuses[questionId] != GuidedDecisionStatus.LocalReviewRequired ||
                !selectedOptions.TryGetValue(questionId, out var optionId) ||
                question.Options.FirstOrDefault(option => option.Id == optionId) is not
                { Action: GuidedQuestionAction.Resolve, Effect: GuidedQuestionOptionEffect.ChangeMapping or GuidedQuestionOptionEffect.Exclude } option)
            {
                return null;
            }

            return (question, option);
        }
    }

    /// <summary>Counts the decision resolved only once its mapping override has really been applied (FLOW-02).</summary>
    public bool MarkOverrideApplied(string questionId)
    {
        lock (sync)
        {
            if (GetPendingOverride(questionId) is null)
                return false;
            appliedOverrideQuestions.Add(questionId);
            applyFailures.Remove(questionId);
            statuses[questionId] = GuidedDecisionStatus.Resolved;
            localVerificationEvidence[questionId] = "Applied as a reviewed local mapping override.";
            hasLocallyVerifiedInformation = true;
            ReopenEligibleDependents();
            return true;
        }
    }

    /// <summary>Bounded, non-secret summary of recorded apply failures for diagnostics.</summary>
    public string DescribeApplyFailures()
    {
        lock (sync)
            return string.Join(";", applyFailures.Take(3).Select(pair => $"{pair.Key}:{new string(pair.Value.Where(char.IsLetterOrDigit).Take(32).ToArray())}"));
    }

    /// <summary>Keeps the decision open and records why applying the chosen mapping failed so the UI can offer retry (REG-19).</summary>
    public void MarkApplyFailed(string questionId, string reason)
    {
        lock (sync)
        {
            if (questions.ContainsKey(questionId) && statuses[questionId] == GuidedDecisionStatus.LocalReviewRequired)
                applyFailures[questionId] = reason;
        }
    }

    /// <summary>Records a free-text answer; the decision stays under review until its proposals are confirmed (REG-07).</summary>
    public bool TryAnswerWithText(string questionId, long cardRevision, string text)
    {
        var trimmed = text.Trim();
        if (trimmed.Length is 0 or > 600) return false;
        lock (sync)
        {
            if (!questions.TryGetValue(questionId, out var question) || question.CardRevision != cardRevision ||
                requiresRevalidation.Contains(questionId) || !DependenciesResolved(question))
                return false;
            if (statuses[questionId] != GuidedDecisionStatus.Open && !applyFailures.Remove(questionId))
                return false;
            selectedOptions.Remove(questionId);
            answerTexts[questionId] = trimmed;
            answers[question.DecisionId!] = "text:" + trimmed;
            statuses[questionId] = GuidedDecisionStatus.LocalReviewRequired;
            return true;
        }
    }

    public string? GetAnswerText(string questionId)
    {
        lock (sync) return answerTexts.GetValueOrDefault(questionId);
    }

    public void ReconcileLocalEvidence(
        IReadOnlySet<string> currentEvidenceIds,
        IReadOnlySet<string> verifiedProfileEvidenceIds,
        IReadOnlySet<string>? overriddenProfileEvidenceIds = null)
    {
        lock (sync)
        {
            foreach (var question in questions.Values.ToArray())
            {
                var status = statuses[question.Id];
                var preflightEvidenceIds = question.EvidenceIds
                    .Where(id => id.StartsWith("preflight-", StringComparison.Ordinal))
                    .ToArray();
                var selectedEffect = selectedOptions.TryGetValue(question.Id, out var optionId)
                    ? question.Options.FirstOrDefault(option => option.Id == optionId)?.Effect
                    : null;
                var hasCurrentProfileEvidence = question.EvidenceIds.Any(verifiedProfileEvidenceIds.Contains);

                // Standards-mapping questions are reconciled once the matching override exists (FLOW-12).
                if (status is GuidedDecisionStatus.VerificationPending or GuidedDecisionStatus.LocalReviewRequired &&
                    selectedEffect is GuidedQuestionOptionEffect.ChangeMapping or GuidedQuestionOptionEffect.Exclude &&
                    (appliedOverrideQuestions.Contains(question.Id) ||
                     (overriddenProfileEvidenceIds is not null && question.EvidenceIds.Any(id =>
                         id.StartsWith("profile-map-", StringComparison.Ordinal) && overriddenProfileEvidenceIds.Contains(id)))))
                {
                    statuses[question.Id] = GuidedDecisionStatus.Resolved;
                    status = GuidedDecisionStatus.Resolved;
                    localVerificationEvidence.TryAdd(question.Id, "Resolved by an applied mapping override.");
                }

                var unsupportedKeepMapping = selectedEffect == GuidedQuestionOptionEffect.KeepExistingMapping &&
                    !hasCurrentProfileEvidence;
                var staleKeepMapping = unsupportedKeepMapping &&
                    question.EvidenceIds.Any(id => id.StartsWith("profile-map-", StringComparison.Ordinal));

                if (status == GuidedDecisionStatus.Resolved && unsupportedKeepMapping)
                {
                    statuses[question.Id] = GuidedDecisionStatus.LocalReviewRequired;
                    status = GuidedDecisionStatus.LocalReviewRequired;
                }

                if ((status is GuidedDecisionStatus.VerificationPending or GuidedDecisionStatus.LocalReviewRequired) &&
                    preflightEvidenceIds.Length > 0 && preflightEvidenceIds.All(id => !currentEvidenceIds.Contains(id)) &&
                    !staleKeepMapping)
                {
                    statuses[question.Id] = GuidedDecisionStatus.Resolved;
                    status = GuidedDecisionStatus.Resolved;
                    localVerificationEvidence.TryAdd(question.Id, "Resolved by current local preview evidence.");
                }

                if (status == GuidedDecisionStatus.Blocked && DependenciesResolved(question))
                {
                    statuses[question.Id] = GuidedDecisionStatus.Open;
                    questions[question.Id] = question with { CardRevision = question.CardRevision + 1 };
                    requiresRevalidation.Remove(question.Id);
                }
                else if (requiresRevalidation.Contains(question.Id) && status == GuidedDecisionStatus.Resolved &&
                    !hasCurrentProfileEvidence && preflightEvidenceIds.Any(id => currentEvidenceIds.Contains(id)))
                {
                    statuses[question.Id] = GuidedDecisionStatus.LocalReviewRequired;
                }
                else if (requiresRevalidation.Contains(question.Id) && status == GuidedDecisionStatus.Resolved &&
                    !staleKeepMapping && preflightEvidenceIds.Length > 0 && preflightEvidenceIds.All(id => !currentEvidenceIds.Contains(id)))
                {
                    requiresRevalidation.Remove(question.Id);
                }
            }

            ReopenEligibleDependents();
        }
    }

    private void ReopenEligibleDependents()
    {
        foreach (var question in questions.Values
            .Where(item => statuses[item.Id] == GuidedDecisionStatus.Blocked && DependenciesResolved(item)).ToArray())
        {
            statuses[question.Id] = GuidedDecisionStatus.Open;
            questions[question.Id] = question with { CardRevision = question.CardRevision + 1 };
            requiresRevalidation.Remove(question.Id);
        }
    }
}
