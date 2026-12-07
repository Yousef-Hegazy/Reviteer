using Reviteer.Contracts;

namespace Reviteer.Desktop.Features.AiProviders;

public sealed partial class ConversionQuestionSession
{
    private int turn;
    private int dispatchCount;
    private long chargedInput;
    private long chargedOutput;

    private readonly Dictionary<(string Locale, string Delivery), AiTokenUsageSummary> usage = new();

    internal SemaphoreSlim ExecutionGate { get; } = new(1, 1);

    internal bool IsAttemptLimitReached(int maxAttempts)
    {
        lock (sync) return dispatchCount >= maxAttempts;
    }

    internal int NextAttempt()
    {
        lock (sync) return ++turn;
    }

    internal bool TryBeginDispatch(int input, int output, int inputBudget, int outputBudget, int maxAttempts, out int dispatchNumber)
    {
        lock (sync)
        {
            dispatchNumber = dispatchCount;
            // No session-wide cap: usage is only counted. Spend is governed by the gateway (managed) or the user's key;
            // a single turn is still bounded by its round limit in the tool-calling loop.
            dispatchNumber = ++dispatchCount;
            chargedInput += input;
            chargedOutput += output;
            return true;
        }
    }

    internal void CompleteDispatch(
        string locale,
        string delivery,
        AiTokenUsageSummary actual,
        int inputEstimate,
        int outputLimit)
    {
        lock (sync)
        {
            chargedInput = Math.Max(0, chargedInput - inputEstimate) + (actual.PromptTokens > 0 ? actual.PromptTokens : inputEstimate);
            chargedOutput = Math.Max(0, chargedOutput - outputLimit) + (actual.CompletionTokens > 0 ? actual.CompletionTokens : outputLimit);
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
