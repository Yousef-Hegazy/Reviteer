using System.Text.Json;
using Reviteer.Contracts;

namespace Reviteer.Desktop.Features.AiProviders;

/// <summary>Stage of the guided conversation the model is being asked to help with.</summary>
public enum ConversionAiPhase
{
    /// <summary>Ask clarifying questions and propose mappings (read-only tools).</summary>
    Questions,
    /// <summary>Explain the plan after the last answer; no new questions allowed.</summary>
    PlanSummary,
    /// <summary>Report what was built and skipped using the read-only build status tool.</summary>
    PostBuild
}

/// <summary>Collects valid mapping.propose results observed in tool traces so the host can bind them to the intent.</summary>
public sealed class MappingProposalCollector
{
    public const int MaxProposals = 64;
    private readonly object sync = new();
    private readonly List<McpProposeMappingsResponse> responses = [];

    public void Add(McpProposeMappingsResponse response)
    {
        lock (sync) responses.Add(response);
    }

    /// <summary>Merges valid proposals for the given revision and fingerprint (later calls win per layer/element).</summary>
    public GuidedMappingPlan? Build(long revision, string fingerprint)
    {
        lock (sync)
        {
            var matching = responses.Where(r => r.Revision == revision &&
                string.Equals(r.Fingerprint, fingerprint, StringComparison.Ordinal)).ToArray();
            if (matching.Length == 0) return null;
            var merged = new Dictionary<string, McpValidatedMappingProposal>(StringComparer.Ordinal);
            foreach (var proposal in matching.SelectMany(r => r.Proposals).Where(p => p.IsValid))
                merged[$"{proposal.CadLayer}\u001f{proposal.ElementId}\u001f{proposal.ApplyToLayer}"] = proposal;
            if (merged.Count == 0) return null;
            return new GuidedMappingPlan(matching[^1].FileScopeId, revision, fingerprint,
                merged.Values.Take(MaxProposals).ToArray(), matching.Sum(r => r.RejectedCount));
        }
    }
}

public static class ConversionPhaseMessages
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static IReadOnlyList<AiChatMessage> Build(ConversionQuestionContext context)
    {
        var language = context.Locale == "ar" ? "Arabic" : "English";
        var system = context.Phase == ConversionAiPhase.PlanSummary
            ? $"""
              You are the Reviteer conversion assistant. The user has finished answering your questions.
              Write a short plain-text summary in {language} (under 900 characters, no Markdown, no JSON) of what Reviteer will build,
              why (the decisions the user made), the assumptions that were defaulted, and any blockers that still need attention.
              Do not ask questions, do not request new decisions, and never claim anything was built, applied or approved.
              Applying mappings and building happen only after the user approves them in the app. Use only the supplied facts.
              """
            : $"""
              You are the Reviteer conversion assistant. A build has finished. Call the read-only build status tool once with the supplied
              jobScopeId, then write a short plain-text report in {language} (under 900 characters, no Markdown, no JSON) of what was built,
              what was skipped, and any warnings or errors. Do not start, cancel, retry or modify anything, and do not ask questions.
              Use only facts returned by the tool.
              """;
        var facts = JsonSerializer.Serialize(new
        {
            locale = context.Locale,
            userNote = context.UserNote,
            mcpScope = context.McpScope,
            jobScopeId = context.BuildJobScopeId,
            facts = context.PhaseFacts,
            answers = context.Session.GetAnswers()
        }, JsonOptions);
        return [new AiChatMessage(AiMessageRole.System, system), new AiChatMessage(AiMessageRole.User, facts)];
    }
}
