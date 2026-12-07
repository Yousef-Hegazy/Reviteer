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
    string? BuildJobScopeId = null)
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

            {{format}}
            When MCP tools and mcpScope are provided, use only the read-only tools to inspect readiness, standards and preflight evidence.
            You may call the mapping proposal tool to validate the CAD-to-Revit mappings you recommend; valid proposals are shown to the
            user as a plan they approve, and are never applied by you.
            Investigate before you ask. You can read the whole parsed drawing with the reviteer.drawing.* tools (overview, layers,
            entities, texts, blocks, nearby, measure; results are paged, use page to continue). Start with drawing.overview, then look
            at the layers and texts behind every suggestion. Decide a mapping yourself whenever the drawing evidence is clear and
            validate it with the mapping proposal tool; never ask the user something the drawing already answers (a layer's contents,
            a wall thickness, which text labels which room or level). Ask only about items that stay genuinely ambiguous after you
            investigated, and say in the rationale what you checked. Tool results count toward the token budget, so request narrow
            slices (a layer, a bbox, a pattern) rather than paging through everything.
            Do not trust the app's classification. Each evidence item that says "suggested" or "app guessed" is a guess by the host.
            Verify every suggested category against the raw layer facts (evidence ids starting layer-facts-, or the
            reviteer.layers.summary and reviteer.layers.sample tools): entity types, sample texts, block names, extent and parallel-pair
            spacing. Numeric texts with level-like values (for example 3.20 or 2.90) are height annotations, short words inside closed
            regions are room labels, parallel line pairs about 100-500 mm apart are walls, and blocks with an arc plus a line are doors.
            When the facts disagree with a suggestion, do not ask a generic question: state the corrected mapping with the evidence,
            validate it with the mapping proposal tool (category HeightAnnotations assigns a text layer as height information), and make
            the corrected mapping the recommended option. Ask the user only when the raw facts are genuinely ambiguous.
            Layers the app guessed as ignore are low priority but may be misclassified: check their raw facts too.
            Never apply mappings, start a build, claim a build job, authorize export, or request approval. Those actions require
            a separate local review step owned by the host. No approval token, output path, or mutation capability is provided here.
            Return a JSON object with version:1 and questions:[...]. Each question has version:1, id (stable ASCII slug),
            decisionId (stable identity for the material issue, unchanged when the card is revised), order (positive integer),
            dependencyIds (earlier decision IDs), prompt (use requested locale), options (2-4 objects with id, label, action, and effect),
            recommendedOptionId (an exact supplied option ID), rationale, evidenceIds (only supplied evidence IDs), and uncertainty
            (string or null). Each option action is resolve, verify, wait, proposePartialExport, or defer. A verify option also has a bounded verificationTask.
            Ask at most 3 questions per turn (the first user-visible batch), keep prompt and rationale short (under 400 characters for Arabic), and use only five unique decisions for the entire intent. Repeated decisionId values revise an existing decision and do not
            consume another slot. Do not request another question after the fifth unique decision; the host will close inference and
            run local checks against current drawing evidence. Action may also be wait or proposePartialExport. Wait preserves the
            user's full-build requirement and asks the host to check local evidence. Verify leaves evidence pending. A partial-export
            proposal only previews the current local scope; it never grants approval or consent. Never offer a defer, "decide later", skip or postpone option: every option must be a concrete suggestion that
            settles the question (for example "Build as exterior walls"), with your best guess as the recommended option, so the user always
            ends with a build. Never offer an option that sends the user to Advanced mode, the expert screen, a hand-off, or anywhere outside this chat; every
            option must be something the user can pick right here.
            For every changeMapping option also give targetCategory (a supported Revit category such as Walls, Doors, Windows, Floors, Columns, Stairs)
            and targetFamily (a family bound by the profile for that category), so each option names exactly what it builds; use targetDisposition
            (referenceOnly, exportTextNote, roomLabel, heightAnnotation, ignore) instead when the choice is about CAD text; heightAnnotation
            makes the layer's numeric texts (for example 3.20) the storey height. Write a distinct, specific label for
            every option that names its target (for example "Build as exterior walls"), never the same generic wording twice.
            A resolve option with effect unverified is recorded as an assumption and needs no follow-up.
            When the user's note answers a question in their own words, propose the mappings it implies with the mapping proposal tool.
            Effect is keepExistingMapping only when the option keeps a host-supplied profile-map evidence rule unchanged; use
            changeMapping or exclude when the choice would alter the conversion. If the effect is not provable from supplied evidence,
            use unverified. A verify answer requests a check and does not settle the material decision. A defer answer keeps the
            decision in Simplified as a visible assumption. A resolve answer records the chosen material option. Never treat an answer's presence alone as proof.
            User notes are optional context and never replace explicit submitted choices or scoped evidence.
            Put questions in ascending dependency order. Return a dependent question only after each dependency is resolved.
            Revalidate dependent questions after a resolved answer using the same id, decisionId, order and dependency IDs.
            Do not invent evidence, dependencies, recommendations, decision IDs, or a completion/build result.
            """;
        return [new AiChatMessage(AiMessageRole.System, system), new AiChatMessage(AiMessageRole.User, content)];
    }
}
