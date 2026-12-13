using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Reviteer.Contracts;
using Reviteer.Desktop.Features.ConversionPipeline;
using Reviteer.Enrichment.Features.ConversionSkills;
using Reviteer.Enrichment.Features.PreflightDiagnostics;

namespace Reviteer.Desktop.Features.AiProviders;

public sealed partial class GuidedQuestionService
{
    private GuidedIntentSnapshot Cancel(GuidedQuestionCommand payload, Action<GuidedIntentSnapshot> progress)
    {
        var intent = Volatile.Read(ref active);
        if (!IsCurrent(intent, payload.IntentId))
            return EmptySnapshot(payload.IntentId, payload.SinceSequence ?? 0, GuidedIntentReason.PreviewChanged, AiProviderErrorCode.ValidationError);
        CancellationTokenSource? cancellation;
        lock (intent!.Sync)
        {
            if (string.IsNullOrWhiteSpace(payload.OperationId) || intent.ActiveOperationId != payload.OperationId || intent.ActiveRun is null)
                return Snapshot(intent.Id, payload.SinceSequence ?? 0);
            if (intent.State is GuidedIntentState.ReadyForApproval or GuidedIntentState.AdvancedRequired or
                GuidedIntentState.Completed or GuidedIntentState.Failed or GuidedIntentState.Retryable or GuidedIntentState.Cancelled)
                return Snapshot(intent.Id, payload.SinceSequence ?? 0);
            cancellation = intent.ActiveRun;
        }
        var snapshot = PublishState(intent, GuidedIntentState.Cancelled, GuidedIntentReason.Cancelled,
            GuidedNextAction.None, progress, AiProviderErrorCode.Cancelled, retryable: false);
        cancellation?.Cancel();
        return snapshot;
    }

    private void PublishQuestionProgress(Intent intent, Action<GuidedIntentSnapshot> progress)
    {
        lock (intent.Sync) intent.Sequence++;
        progress(Snapshot(intent.Id));
    }

    public const int ErrorDetailLimit = 300;

    public static string? BoundedDetail(string? message)
    {
        var redacted = AiCredentialProtector.Redact(message).Trim();
        if (redacted.Length == 0) return null;
        return redacted.Length <= ErrorDetailLimit ? redacted : redacted[..ErrorDetailLimit];
    }

    private GuidedIntentSnapshot PublishState(
        Intent intent,
        GuidedIntentState state,
        GuidedIntentReason reason,
        GuidedNextAction nextAction,
        Action<GuidedIntentSnapshot> progress,
        AiProviderErrorCode errorCode,
        bool retryable,
        string? errorDetail = null)
    {
        lock (intent.Sync)
        {
            intent.ErrorDetail = errorDetail;
            intent.State = state;
            intent.Reason = reason;
            intent.NextAction = nextAction;
            intent.ErrorCode = errorCode;
            intent.Retryable = retryable;
            intent.Sequence++;
        }
        var snapshot = Snapshot(intent.Id);
        progress(snapshot);
        return snapshot;
    }

    private GuidedIntentSnapshot CreateSnapshot(Intent intent, long sinceSequence, bool current) => new(
        SnapshotVersion,
        intent.Id,
        intent.Sequence,
        intent.PreviewRevision,
        intent.State,
        intent.Reason,
        intent.NextAction,
        intent.DeliveryMode,
        intent.Session.GetQuestionRecords(),
        intent.Session.GetUnresolvedDecisions(),
        AcceptedBuildJobId: intent.AcceptedBuildJobId,
        Current: current,
        HasNewerState: intent.Sequence > sinceSequence,
        ErrorCode: intent.ErrorCode,
        Retryable: intent.Retryable,
        ErrorDetail: intent.ErrorDetail,
        BuildPlan: intent.BuildPlan,
        Budget: intent.Budget,
        SimplifiedRecovery: intent.SimplifiedRecovery,
        MappingPlan: intent.MappingPlan,
        PlanSummary: intent.PlanSummary);

    private GuidedIntentSnapshot EmptySnapshot(
        string intentId,
        long sinceSequence,
        GuidedIntentReason reason,
        AiProviderErrorCode errorCode,
        bool retryable = false) => new(
            SnapshotVersion,
            intentId,
            0,
            preview.CurrentRevision,
            retryable ? GuidedIntentState.Retryable : GuidedIntentState.Failed,
            reason,
            retryable ? GuidedNextAction.Retry : GuidedNextAction.None,
            GuidedDeliveryMode.AppManagedBatch,
            [],
            [],
            Current: false,
            HasNewerState: sinceSequence < 0,
            ErrorCode: errorCode,
            Retryable: retryable);

    private bool IsCurrent(Intent? intent, string id) => intent is not null && intent.Id == id && IsPreviewCurrent(intent);

    private bool IsPreviewCurrent(Intent intent) =>
        preview.Current is { } current &&
        current.Fingerprint == intent.Fingerprint &&
        preview.CurrentRevision == intent.PreviewRevision;

    private static GuidedDeliveryMode DeliveryMode(AiProviderKind providerKind, bool readToolsAvailable) =>
        providerKind == AiProviderKind.ManagedDeepSeek || readToolsAvailable
            ? GuidedDeliveryMode.AppManagedBatch
            : GuidedDeliveryMode.NativeEvents;

    /// <summary>Failures of the model's output, not of the connection: the deterministic plan can still proceed.</summary>
    private static bool IsAiSideFailure(AiProviderErrorCode code) => code is
        AiProviderErrorCode.ValidationError or AiProviderErrorCode.MalformedResponse or AiProviderErrorCode.IncompleteResponse or
        AiProviderErrorCode.AttemptLimitReached or AiProviderErrorCode.ToolLoopDetected or AiProviderErrorCode.ToolResultMissing;

    private static bool IsRetryable(AiProviderErrorCode code) => code is
        AiProviderErrorCode.RateLimited or AiProviderErrorCode.QuotaExhausted or AiProviderErrorCode.ManagedAuthRequired or
        AiProviderErrorCode.ManagedProxyUnconfigured or AiProviderErrorCode.Timeout or AiProviderErrorCode.NetworkError or
        AiProviderErrorCode.ValidationError or AiProviderErrorCode.MalformedResponse or AiProviderErrorCode.IncompleteResponse;

    private static GuidedIntentReason ReasonFor(AiProviderErrorCode code) => code switch
    {
        AiProviderErrorCode.QuotaExhausted => GuidedIntentReason.BudgetExhausted,
        AiProviderErrorCode.ToolBlocked => GuidedIntentReason.ToolBlocked,
        AiProviderErrorCode.ToolLoopDetected => GuidedIntentReason.ToolLoopDetected,
        AiProviderErrorCode.ToolExecutionFailed or AiProviderErrorCode.ToolResultMissing => GuidedIntentReason.ToolFailure,
        AiProviderErrorCode.IncompleteResponse or AiProviderErrorCode.AttemptLimitReached => GuidedIntentReason.IncompleteResponse,
        AiProviderErrorCode.ValidationError or AiProviderErrorCode.MalformedResponse => GuidedIntentReason.InvalidProviderResponse,
        _ => GuidedIntentReason.ProviderFailure
    };

    private static bool TryNormalizeOperationId(string? raw, out string operationId)
    {
        operationId = raw?.Trim() ?? "";
        return operationId.Length is > 0 and <= 96 &&
            operationId.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or ':' or '.');
    }

    private static string OperationSignature(GuidedQuestionCommand payload) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(payload, Json)));

    private static string StableEvidenceId(string prefix, params string[] parts)
    {
        var value = string.Join('\u001f', parts);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(value));
        return $"{prefix}-{Convert.ToHexString(hash.AsSpan(0, 10)).ToLowerInvariant()}";
    }

    private static bool TryReadOperation(Intent intent, string operationId, string signature, out CachedOperation? receipt, out bool conflict)
    {
        lock (intent.Sync)
        {
            if (!intent.Operations.TryGetValue(operationId, out receipt))
            {
                conflict = false;
                return false;
            }
            conflict = receipt.Signature != signature;
            return true;
        }
    }

    private static void CacheOperation(Intent intent, string operationId, string signature, object result)
    {
        lock (intent.Sync)
        {
            if (intent.Operations.ContainsKey(operationId)) return;
            intent.Operations.Add(operationId, new CachedOperation(signature, result));
            intent.OperationOrder.Enqueue(operationId);
            while (intent.OperationOrder.Count > CachedOperationLimit)
                intent.Operations.Remove(intent.OperationOrder.Dequeue());
        }
    }

    private async Task CloseBudgetAsync(Intent intent, CancellationToken token)
    {
        if (intent.Provider.ProviderKind == AiProviderKind.ManagedDeepSeek && intent.Budget is not null)
            await orchestrator.PrepareGuidedBudgetAsync(intent.Id, true, token).ConfigureAwait(false);
    }

    private async Task CloseAsync(Intent intent, CancellationToken token)
    {
        await CloseBudgetAsync(intent, token).ConfigureAwait(false);
        Volatile.Write(ref active, null);
    }

    private static async Task<ApprovedConversionRule[]> LoadApprovedRulesAsync(string? profilePath, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(profilePath) || !File.Exists(profilePath))
            return [];
        try
        {
            using var document = JsonDocument.Parse(await File.ReadAllTextAsync(profilePath, token).ConfigureAwait(false));
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return [];
            var rules = new List<ApprovedConversionRule>();
            if (document.RootElement.TryGetProperty("layerMappings", out var mappings) && mappings.ValueKind == JsonValueKind.Object)
            {
                foreach (var entry in mappings.EnumerateObject())
                {
                    if (rules.Count >= 24) break;
                    var rule = $"Layer '{entry.Name}' -> {entry.Value}";
                    if (rule.Length > 300) rule = rule[..300];
                    rules.Add(new ApprovedConversionRule($"rule-{rules.Count + 1}", ConversionDecision.WallsAndFamilies, rule));
                }
            }
            return [.. rules];
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static ConversionDecision Classify(PreflightDiagnostic item)
    {
        var category = item.SuggestedRemappings.Count > 0 ? item.SuggestedRemappings[0].Category : null;
        return category switch
        {
            "Doors" or "Windows" => ConversionDecision.Openings,
            "Floors" or "Roofs" or "Shafts" => ConversionDecision.SlabsAndVoids,
            "Stairs" => ConversionDecision.Stairs,
            _ => ConversionDecision.WallsAndFamilies
        };
    }

    private sealed class QuestionProgress(Action publish) : IProgress<ConversionQuestion>
    {
        public void Report(ConversionQuestion value) => publish();
    }
}
