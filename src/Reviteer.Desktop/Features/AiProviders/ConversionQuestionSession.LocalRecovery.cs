using Reviteer.Contracts;

namespace Reviteer.Desktop.Features.AiProviders;

public sealed partial class ConversionQuestionSession
{
    private readonly Dictionary<string, string> localVerificationEvidence = new(StringComparer.Ordinal);

    internal bool TryCompleteLocalEvidence(string questionId, string optionId, long cardRevision, string? evidence)
    {
        if (string.IsNullOrWhiteSpace(evidence) || evidence.Trim().Length > 600)
            return false;

        lock (sync)
        {
            if (!questions.TryGetValue(questionId, out var question) || question.CardRevision != cardRevision ||
                !selectedOptions.TryGetValue(questionId, out var selectedOption) || selectedOption != optionId ||
                statuses[questionId] is not (GuidedDecisionStatus.VerificationPending or GuidedDecisionStatus.LocalReviewRequired))
            {
                return false;
            }

            localVerificationEvidence[questionId] = evidence.Trim();
            statuses[questionId] = GuidedDecisionStatus.Resolved;
            hasLocallyVerifiedInformation = true;
            ReopenEligibleDependents();
            return true;
        }
    }

    internal void ReconcileLocalEvidence(IReadOnlySet<string> currentEvidenceIds, IReadOnlySet<string> verifiedProfileEvidenceIds)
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
