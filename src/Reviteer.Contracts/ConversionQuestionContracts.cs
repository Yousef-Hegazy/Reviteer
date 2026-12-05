namespace Reviteer.Contracts;

public sealed record ConversionQuestionOption(string Id, string Label);

public sealed record ConversionQuestion(
    int Version,
    string Id,
    int Order,
    IReadOnlyList<string> DependencyIds,
    string Prompt,
    IReadOnlyList<ConversionQuestionOption> Options,
    string RecommendedOptionId,
    string Rationale,
    IReadOnlyList<string> EvidenceIds,
    string? Uncertainty);

public sealed record ConversionQuestionBatch(
    int Version,
    IReadOnlyList<ConversionQuestion> Questions,
    string? BuildJobScopeId = null);
