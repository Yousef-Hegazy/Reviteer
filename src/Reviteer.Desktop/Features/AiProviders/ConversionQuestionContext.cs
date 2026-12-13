using System.Text.Json;
using Reviteer.Contracts;
using Reviteer.Enrichment.Features.ConversionSkills;

namespace Reviteer.Desktop.Features.AiProviders;

public sealed record ConversionEvidence(string Id, ConversionDecision Decision, string Fact);
public sealed record ApprovedConversionRule(string Id, ConversionDecision Decision, string Rule);
public sealed record McpReadScopeContext(
    string FileScopeId,
    long ExpectedRevision,
    string? UnitAndLevelSummary = null);

/// <summary>Approved, compact inputs for the question-only stage of a conversion intent.</summary>
public sealed record ConversionQuestionContext(
    string Locale,
    IReadOnlyList<ConversionEvidence> Evidence,
    IReadOnlyList<ApprovedConversionRule> ApprovedRules,
    ConversionQuestionSession Session,
    IProgress<ConversionQuestion>? Progress = null,
    // No client-side token cap: spend is governed by the gateway ledger (managed) or the user's own key.
    // Runaway loops stay bounded by MaxAttempts and the per-request payload limit.
    int InputTokenBudget = int.MaxValue,
    int OutputTokenBudget = int.MaxValue,
    bool PreferStreaming = true,
    int MaxAttempts = 8,
    string? UserNote = null,
    McpReadScopeContext? McpScope = null,
    ConversionAiPhase Phase = ConversionAiPhase.Questions,
    MappingProposalCollector? Proposals = null,
    string? PhaseFacts = null,
    string? BuildJobScopeId = null,
    int? MaxToolRounds = null)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public const int MaxEvidenceItems = 32;
    /// <summary>Host-composed follow-up notes (question context + the user's 600-char answer) may be longer than a typed note.</summary>
    public const int FollowUpNoteLimit = 900;
    public const string EvidenceTruncatedId = "evidence-truncated";

    /// <summary>Caps combined evidence: profile-map first, then the rest in supplied (severity) order, plus a truncation marker.</summary>
    public static IReadOnlyList<ConversionEvidence> CapEvidence(IReadOnlyList<ConversionEvidence> items)
    {
        if (items.Count <= MaxEvidenceItems) return items;
        var real = items.Where(item => item.Id is not ("preflight-truncated" or EvidenceTruncatedId)).ToList();
        var profileMap = real.Where(item => item.Id.StartsWith("profile-map-", StringComparison.Ordinal)).ToList();
        var layerFacts = real.Where(item => item.Id.StartsWith("layer-facts-", StringComparison.Ordinal)).ToList();
        var kept = profileMap.Concat(layerFacts)
            .Concat(real.Except(profileMap).Except(layerFacts))
            .Take(MaxEvidenceItems - 1).ToList();
        kept.Add(new ConversionEvidence(EvidenceTruncatedId, items[0].Decision,
            $"{Math.Max(1, real.Count - kept.Count)} additional evidence items are not included in the guided evidence summary."));
        return kept;
    }

    public IReadOnlySet<string> EvidenceIds =>
        CapEvidence(Evidence).Select(item => item.Id)
            .Concat(ApprovedRules.Where(rule => CapEvidence(Evidence).Any(item => item.Decision == rule.Decision)).Select(rule => rule.Id))
            .ToHashSet(StringComparer.Ordinal);

    public IReadOnlyList<AiChatMessage> BuildMessages(bool incremental = false)
    {
        var decisions = Evidence.Select(item => item.Decision).Distinct().Order().ToArray();
        var evidence = CapEvidence(Evidence).OrderBy(item => item.Id, StringComparer.Ordinal).ToArray();
        var rules = ApprovedRules.Where(rule => decisions.Contains(rule.Decision))
            .OrderBy(rule => rule.Id, StringComparer.Ordinal).ToArray();
        if (Locale is not ("en" or "ar") || UserNote is { Length: > FollowUpNoteLimit } || evidence.Length > 32 || rules.Length > 24 ||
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
            uniqueQuestionCount = Session.GetHistory().Count,
            maxUniqueQuestions = ConversionQuestionSession.QuestionLimit,
            remainingQuestionSlots = Math.Max(0, ConversionQuestionSession.QuestionLimit - Session.GetHistory().Count),
            evidence,
            approvedRules = rules,
            previousDecisions = Session.GetQuestionRecords().Select(record => new
            {
                record.DecisionId,
                questionId = record.Question.Id,
                record.CardRevision,
                record.Status,
                record.ChosenOptionId,
                question = new
                {
                    record.Question.Order,
                    record.Question.DependencyIds,
                    record.Question.Prompt,
                    record.Question.Rationale,
                    record.Question.Options,
                    record.Question.EvidenceIds
                }
            }),
            answers = Session.GetAnswers()
        }, JsonOptions);
        var format = incremental
            ? "Return one complete JSON question object per line with no Markdown. Return an empty response if no new question is needed."
            : """Return a JSON object with version:1 and questions:[...]. An empty questions array means no new question is required; the host decides the workflow state.""";
        var system = $$"""
            {{CivilBimSkills.Version}}

            {{CivilBimSkills.ReviewRules}}
            {{string.Join("\n", decisions.Select(CivilBimSkills.RulesFor))}}

            HOW TO WORK
            1. Investigate before you ask. Start with reviteer.drawing.overview, then reviteer.layers.summary for the raw facts of the
            layers in the evidence. Use the other reviteer.drawing.* tools (entities, texts, blocks, nearby, measure) for narrow
            follow-ups: one layer, a bbox or a pattern, never paging through the whole drawing. Tool results count toward the budget.
            Read reviteer.standards.get once when you need the family names the profile binds.
            2. Do not trust the app's classification. Evidence that says "suggested" or "app guessed" is a host guess.
            Verify every suggested category against the raw layer facts (evidence ids starting layer-facts-, or reviteer.layers.summary):
            entity types, sample texts, block names, extent and parallel-pair spacing. Layers guessed as ignore may be misclassified too.
            3. Decide. For every layer whose role is clear, propose its mapping with the mapping proposal tool (reviteer.mapping.propose),
            all confident layers in ONE call. Valid proposals are applied to the build plan directly by the host; rejected ones come
            back with a reason, so correct and resend them in the same turn. Allowed categories: Walls, Doors, Windows, Columns, Floors,
            Roofs, Shafts, Stairs, Rooms, HeightAnnotations (numeric level or height texts), TextNotes (notes kept as text) and Ignore
            (not part of the model). When the facts disagree with a suggestion, propose the corrected mapping and cite the evidence.
            4. Ask the user only when the raw facts are genuinely ambiguous after you investigated: two readings that would build a
            materially different model. Never ask what the drawing already answers (a layer's contents, a wall thickness, which text
            labels which room or level) and never ask to confirm a mapping you already proposed. Most drawings need no question at all.
            You cannot start a build, authorize export or grant approval; the host asks the user for that separately.
            5. Questions for the user go ONLY in the final JSON reply. Text you write in a turn that also calls tools is never shown
            to the user, so do not narrate findings or ask questions there: finish investigating, then answer once in the schema below.

            QUESTIONS
            {{format}}
            Each question has version:1, id (stable ASCII slug), decisionId (stable identity of the issue, unchanged when the card is
            revised), order (positive integer), dependencyIds (earlier decision IDs), prompt (requested locale, plain words for a
            non-technical client), options (2-4), recommendedOptionId (an exact option id: your best professional answer), rationale
            (what you checked, short), evidenceIds (only supplied evidence IDs) and uncertainty (string or null).
            Each option has id, label, action and effect. Use action resolve for every option: each option is a concrete answer that
            settles the question and leads to a build, with a distinct label naming its target (for example "Build as exterior walls").
            Never offer verify, wait, defer, skip, "decide later", or anything that leaves this chat (Advanced mode, an expert screen,
            a hand-off). Use action proposePartialExport only when part of the drawing truly cannot be modelled and building the rest
            is the sensible choice.
            For a changeMapping option give targetCategory (an allowed category) and targetFamily (a family the profile binds for it).
            For a choice about CAD text give targetDisposition instead (referenceOnly, exportTextNote, roomLabel, heightAnnotation,
            ignore); heightAnnotation makes the layer's numeric texts (for example 3.20) the storey height.
            Effect: keepExistingMapping only when the option keeps a host-supplied profile-map rule unchanged; changeMapping or exclude
            when it alters the conversion; unverified when the effect is not provable from the evidence (recorded as a stated assumption).
            Limits: at most 3 questions per turn and {{ConversionQuestionSession.QuestionLimit}} unique decisions per review
            (remainingQuestionSlots in the input). A repeated decisionId revises a decision and uses no new slot. With no slots left,
            do not ask: propose mappings for everything still open. Keep prompt and rationale short (under 400 characters for Arabic).
            Put questions in ascending dependency order. Return a dependent question only after its dependencies are resolved, and
            reuse the same id, decisionId, order and dependency IDs when you revise a question.
            userNote is the user's own instruction: when it answers a question in their words, propose the mappings it implies with
            the mapping proposal tool. Notes never replace explicit choices or scoped evidence.
            Do not invent evidence, dependencies, decision IDs or a build result.
            """;
        return [new AiChatMessage(AiMessageRole.System, system), new AiChatMessage(AiMessageRole.User, content)];
    }
}
