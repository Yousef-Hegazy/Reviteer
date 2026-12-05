using Reviteer.Contracts;

namespace Reviteer.Desktop.Features.AiProviders;

public sealed partial class ConversionQuestionSession
{
    private int attempt;
    private long chargedInput;
    private long chargedOutput;

    private readonly Dictionary<(string Locale, string Delivery), AiTokenUsageSummary> usage = new();

    internal SemaphoreSlim ExecutionGate { get; } = new(1, 1);

    internal int NextAttempt() => ++attempt;

    internal bool CanDispatch(int input, int output, int inputBudget, int outputBudget, int maxAttempts) =>
        attempt < maxAttempts && chargedInput + input <= inputBudget && chargedOutput + output <= outputBudget;

    internal void RecordUsage(string locale, string delivery, AiTokenUsageSummary actual, int inputEstimate, int outputLimit)
    {
        lock (sync)
        {
            chargedInput += actual.PromptTokens > 0 ? actual.PromptTokens : inputEstimate;
            chargedOutput += actual.CompletionTokens > 0 ? actual.CompletionTokens : outputLimit;
            var key = (locale, delivery);
            var prior = usage.GetValueOrDefault(key) ?? new AiTokenUsageSummary(0, 0, 0, 0);
            usage[key] = new AiTokenUsageSummary(
                prior.PromptTokens + actual.PromptTokens,
                prior.CompletionTokens + actual.CompletionTokens,
                prior.TotalTokens + actual.TotalTokens,
                prior.CachedPromptTokens + actual.CachedPromptTokens);
        }
    }

    public IReadOnlyDictionary<(string Locale, string Delivery), AiTokenUsageSummary> GetUsage()
    {
        lock (sync) return new Dictionary<(string Locale, string Delivery), AiTokenUsageSummary>(usage);
    }
}
