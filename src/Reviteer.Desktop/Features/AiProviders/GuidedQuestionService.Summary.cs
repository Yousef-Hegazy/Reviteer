using System.Runtime.Versioning;
using Reviteer.Contracts;

namespace Reviteer.Desktop.Features.AiProviders;

/// <summary>Plan phase: binds AI mapping proposals to the intent and asks the model to explain the plan after the last answer.</summary>
[SupportedOSPlatform("windows")]
public sealed partial class GuidedQuestionService
{
    internal const int SummaryOutputLimit = 1024;
    private const int SummaryMaxChars = 1200;

    private static void BindMappingPlan(Intent intent, MappingProposalCollector? collector)
    {
        if (collector is null) return;
        var plan = collector.Build(intent.PreviewRevision, intent.Fingerprint);
        if (plan is null) return;
        lock (intent.Sync)
        {
            intent.MappingPlan = plan;
            intent.Sequence++;
        }
    }

    /// <summary>
    /// Best-effort post-answer turn: no new questions, only an explanation of the plan, assumptions and blockers.
    /// Failure never blocks the local plan; the summary is simply left empty.
    /// </summary>
    private async Task AttachPlanSummaryAsync(Intent intent, GuidedBuildPlanSummary plan, CancellationToken token)
    {
        if (intent.Session.GetQuestionRecords().Count == 0 || intent.Budget?.Status == GuidedBudgetStatus.Refused)
            return;
        // One summary per distinct set of answers and revision; local rechecks of the same plan reuse it.
        var signature = $"{intent.PreviewRevision}|{System.Text.Json.JsonSerializer.Serialize(intent.Session.GetAnswers(), Json)}";
        lock (intent.Sync)
        {
            if (string.Equals(intent.SummarySignature, signature, StringComparison.Ordinal)) return;
            intent.SummarySignature = signature;
        }
        var locale = intent.Locale is "ar" ? "ar" : "en";
        var facts = System.Text.Json.JsonSerializer.Serialize(new
        {
            plan.BuildableGeometryCount,
            plan.ExcludedElementCount,
            plan.DefaultedItemCount,
            plan.UnresolvedItemCount,
            plan.MissingCategories,
            plan.BuiltCategories,
            proposedMappings = intent.MappingPlan?.Proposals.Select(p => new
            {
                p.CadLayer,
                p.Category,
                p.Family,
                p.LevelName,
                p.AffectedElementCount
            }),
            unresolvedDecisions = intent.Session.GetUnresolvedDecisions().Count
        }, Json);
        var readScope = intent.FileScopeId is { } scopeId ? new McpReadScopeContext(scopeId, intent.PreviewRevision) : null;
        var context = new ConversionQuestionContext(locale, [], [], intent.Session, PreferStreaming: false,
            MaxAttempts: AttemptLimit, McpScope: readScope, Phase: ConversionAiPhase.PlanSummary, PhaseFacts: facts);
        var summary = await RunPhaseAsync(intent, context, token).ConfigureAwait(false);
        lock (intent.Sync)
        {
            intent.PlanSummary = summary;
            intent.Sequence++;
        }
    }

    /// <summary>Post-build turn: the model reads build.status for the given job scope and reports what was built or skipped.</summary>
    public async Task<string?> SummarizeBuildAsync(string intentId, string jobScopeId, CancellationToken token)
    {
        var intent = Volatile.Read(ref active);
        if (intent is null || !string.Equals(intent.Id, intentId, StringComparison.Ordinal))
            throw new KeyNotFoundException("Conversion intent is not active.");
        var context = new ConversionQuestionContext(intent.Locale is "ar" ? "ar" : "en", [], [], intent.Session,
            PreferStreaming: false, MaxAttempts: AttemptLimit, Phase: ConversionAiPhase.PostBuild, BuildJobScopeId: jobScopeId);
        return await RunPhaseAsync(intent, context, token).ConfigureAwait(false);
    }

    private async Task<string?> RunPhaseAsync(Intent intent, ConversionQuestionContext context, CancellationToken token)
    {
        try
        {
            var result = await orchestrator.ExecuteAsync(new AiOrchestrationRequest(
                intent.Id, intent.Provider.ProviderKind, intent.Provider.ProfileId, intent.Provider.ModelId, [],
                MaxOutputTokens: SummaryOutputLimit, ManagedSharingApproved: true, ConversionQuestions: context), token)
                .ConfigureAwait(false);
            if (result.ManagedBudget is { } budget) UpdateBudget(intent, budget);
            if (!result.Succeeded || string.IsNullOrWhiteSpace(result.Content)) return null;
            var text = result.Content.Trim();
            return text.Length <= SummaryMaxChars ? text : text[..SummaryMaxChars];
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }
}
