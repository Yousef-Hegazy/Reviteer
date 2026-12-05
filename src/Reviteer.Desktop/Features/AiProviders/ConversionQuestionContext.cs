using System.Text.Json;
using Reviteer.Contracts;
using Reviteer.Enrichment.Features.ConversionSkills;

namespace Reviteer.Desktop.Features.AiProviders;

public sealed record ConversionEvidence(string Id, ConversionDecision Decision, string Fact);
public sealed record ApprovedConversionRule(string Id, ConversionDecision Decision, string Rule);
public sealed record McpBuildScopeContext(
    string FileScopeId,
    long ExpectedRevision,
    string ExpectedFingerprint,
    string ApprovalToken,
    string OutputPath,
    string? UnitAndLevelSummary = null);

/// <summary>Approved, compact inputs for the question-only stage of a conversion intent.</summary>
public sealed record ConversionQuestionContext(
    string Locale,
    IReadOnlyList<ConversionEvidence> Evidence,
    IReadOnlyList<ApprovedConversionRule> ApprovedRules,
    ConversionQuestionSession Session,
    IProgress<ConversionQuestion>? Progress = null,
    int InputTokenBudget = 131072,
    int OutputTokenBudget = 65536,
    bool PreferStreaming = true,
    int MaxAttempts = 8,
    string? UserNote = null,
    McpBuildScopeContext? McpScope = null,
    Func<long, string, string>? RefreshBuildApproval = null)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public IReadOnlySet<string> EvidenceIds =>
        Evidence.Select(item => item.Id)
            .Concat(ApprovedRules.Where(rule => Evidence.Any(item => item.Decision == rule.Decision)).Select(rule => rule.Id))
            .ToHashSet(StringComparer.Ordinal);

    public IReadOnlyList<AiChatMessage> BuildMessages(bool incremental = false)
    {
        var decisions = Evidence.Select(item => item.Decision).Distinct().Order().ToArray();
        var evidence = Evidence.OrderBy(item => item.Id, StringComparer.Ordinal).ToArray();
        var rules = ApprovedRules.Where(rule => decisions.Contains(rule.Decision))
            .OrderBy(rule => rule.Id, StringComparer.Ordinal).ToArray();
        if (Locale is not ("en" or "ar") || UserNote is { Length: > 600 } || evidence.Length > 32 || rules.Length > 24 ||
            evidence.Any(item => item.Id.Length is 0 or > 160 || item.Fact.Length > 300) ||
            rules.Any(rule => rule.Id.Length is 0 or > 160 || rule.Rule.Length > 300))
        {
            throw new JsonException("Conversion evidence or locale exceeds the supported bounds.");
        }

        var content = JsonSerializer.Serialize(new
        {
            locale = Locale,
            userNote = UserNote,
            mcpScope = McpScope,
            evidence,
            approvedRules = rules,
            previousQuestions = Session.GetHistory(),
            answers = Session.GetAnswers()
        }, JsonOptions);
        var format = incremental
            ? "Return one JSON question object per line with no Markdown. Return an empty response if there are no questions."
            : """Return a JSON object with version:1 and questions:[...], or {"version":1,"questions":[],"buildJobScopeId":"<jobScopeId>"} when a build was started.""";
        var system = $$"""
            {{CivilBimSkills.Version}}

            {{CivilBimSkills.ReviewRules}}
            {{string.Join("\n", decisions.Select(CivilBimSkills.RulesFor))}}

            {{format}}
            When MCP tools and mcpScope are provided:
            - Inspect preflight with reviteer_preflight_get if needed, and propose/apply confident layer mappings with reviteer_mapping_propose + reviteer_mapping_apply.
            - If reviteer_mapping_apply succeeds, use its returned newRevision, newFingerprint, and updatedApprovalToken when calling reviteer_build_start.
            - If no user clarification is needed, call reviteer_build_start directly using mcpScope.fileScopeId, mcpScope.expectedRevision, mcpScope.expectedFingerprint, mcpScope.approvalToken, and allowPartialExport: true.
            - Once reviteer_build_start returns jobScopeId, stop calling tools and immediately return {"version":1,"questions":[],"buildJobScopeId":"<jobScopeId>"}.
            - Only return questions: [...] when material ambiguity remains.
            Each question has version:1, id (stable ASCII slug), order (positive integer), dependencyIds (earlier question IDs),
            prompt (use requested locale), options (2-4 objects with id and label), recommendedOptionId (exactly one option ID),
            rationale, evidenceIds (from supplied IDs), and uncertainty (string or null).
            Use option ID verify for gathering evidence and defer for handing the decision to Advanced review.
            User notes are optional context and never replace explicit submitted choices or scoped evidence.
            Put questions in ascending order. Revalidate queued dependent questions after their dependencies have
            answers. To confirm or revise a queued question, return it with the same id, order and dependency IDs.
            """;
        return [new AiChatMessage(AiMessageRole.System, system), new AiChatMessage(AiMessageRole.User, content)];
    }
}
