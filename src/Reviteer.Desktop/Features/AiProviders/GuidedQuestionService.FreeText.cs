using Reviteer.Contracts;

namespace Reviteer.Desktop.Features.AiProviders;

public sealed partial class GuidedQuestionService
{
    internal const string NoProposalsReason = "NoProposals";

    /// <summary>
    /// Answers a question in the user's own words (REG-07): the text goes to a follow-up AI turn that returns validated
    /// mapping proposals, which the user confirms. When nothing usable comes back the card says so instead of ignoring the text.
    /// </summary>
    private async Task<GuidedQuestionAnswerResponse> AnswerWithTextAsync(
        Intent intent,
        GuidedQuestionCommand payload,
        string operationId,
        Action<GuidedIntentSnapshot> progress,
        CancellationToken token)
    {
        var text = payload.AnswerText?.Trim() ?? "";
        if (text.Length is 0 or > 600 || payload.CardRevision is not { } revision || string.IsNullOrWhiteSpace(payload.QuestionId) ||
            !intent.Session.TryAnswerWithText(payload.QuestionId, revision, text))
        {
            return new GuidedQuestionAnswerResponse(false, false, operationId, Snapshot(intent.Id), GuidedIntentReason.EvidenceRequired);
        }

        var question = intent.Session.GetHistory().First(item => item.Id == payload.QuestionId);
        var prompt = question.Prompt.Length <= 200 ? question.Prompt : question.Prompt[..200];
        var note = $"The user answered the question \"{prompt}\" (decision {question.DecisionId}) in their own words: {text}";
        MappingPlanSignature(intent, out var before);
        var snapshot = await RunWithOperationCancellationAsync(intent, payload with { Note = note }, progress, token).ConfigureAwait(false);
        MappingPlanSignature(intent, out var after);
        if (before == after || after == 0)
        {
            intent.Session.MarkApplyFailed(payload.QuestionId, NoProposalsReason);
            lock (intent.Sync) intent.Sequence++;
            snapshot = Snapshot(intent.Id);
        }

        return new GuidedQuestionAnswerResponse(true, false, operationId, snapshot);
    }

    private static void MappingPlanSignature(Intent intent, out int signature)
    {
        lock (intent.Sync)
            signature = intent.MappingPlan is { } plan
                ? HashCode.Combine(plan.Proposals.Count, string.Join('|', plan.Proposals.Select(p => $"{p.CadLayer}:{p.Category}:{p.Family}")))
                : 0;
    }
}
