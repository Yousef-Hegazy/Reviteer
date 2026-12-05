using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Reviteer.Contracts;
using Reviteer.Desktop.Features.ConversionPipeline;
using Reviteer.Desktop.Features.ScopedMcp;
using Reviteer.Enrichment.Features.ConversionSkills;
using Reviteer.Enrichment.Features.PreflightDiagnostics;
using Reviteer.Standards.Features.ProfileLoader;

namespace Reviteer.Desktop.Features.AiProviders;

[SupportedOSPlatform("windows")]
public sealed partial class GuidedQuestionService(
    PreviewSession preview,
    IRevitReadinessService readiness,
    AiToolCallingOrchestrator orchestrator,
    McpScopeRegistry? scopeRegistry = null,
    LocalBuildAuthorityService? localBuildAuthority = null,
    IFirmProfileLoader? profileLoader = null,
    OverrideStore? overrideStore = null) : IDisposable
{
    internal const int OutputLimit = 4096;
    internal const int AttemptLimit = 16;
    private const int SnapshotVersion = 3;
    private const int CachedOperationLimit = 64;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly SemaphoreSlim gate = new(1, 1);
    private Intent? active;

    private sealed record CachedOperation(string Signature, object Response);

    private sealed class Intent(
        string id,
        string fingerprint,
        long previewRevision,
        GuidedQuestionProviderSelection provider,
        ConversionQuestionSession session,
        GuidedBudgetSnapshot? budget,
        string? fileScopeId,
        GuidedDeliveryMode deliveryMode)
    {
        public string Id { get; } = id;
        public string Fingerprint { get; set; } = fingerprint;
        public long PreviewRevision { get; set; } = previewRevision;
        public GuidedQuestionProviderSelection Provider { get; } = provider;
        public ConversionQuestionSession Session { get; } = session;
        public GuidedBudgetSnapshot? Budget { get; set; } = budget;
        public string? FileScopeId { get; } = fileScopeId;
        public GuidedDeliveryMode DeliveryMode { get; } = deliveryMode;
        public string? AcceptedBuildJobId { get; set; }
        public GuidedBuildPlanSummary? BuildPlan { get; set; }
        public object Sync { get; } = new();
        public long Sequence { get; set; } = 1;
        public GuidedIntentState State { get; set; } = GuidedIntentState.Preparing;
        public GuidedIntentReason Reason { get; set; }
        public GuidedNextAction NextAction { get; set; } = GuidedNextAction.ContinueCheck;
        public AiProviderErrorCode ErrorCode { get; set; }
        public bool Retryable { get; set; }
        public bool Suspended { get; set; }
        public string? Locale { get; set; }
        public CancellationTokenSource? ActiveRun { get; set; }
        public string? ActiveOperationId { get; set; }
        public Dictionary<string, CachedOperation> Operations { get; } = new(StringComparer.Ordinal);
        public Queue<string> OperationOrder { get; } = new();
    }

    public void Dispose()
    {
        var intent = Volatile.Read(ref active);
        intent?.ActiveRun?.Cancel();
        gate.Dispose();
    }

    internal GuidedIntentSnapshot Snapshot(string intentId, long sinceSequence = 0)
    {
        var intent = Volatile.Read(ref active);
        if (intent is null || intent.Id != intentId)
            return EmptySnapshot(intentId, sinceSequence, GuidedIntentReason.PreviewChanged, AiProviderErrorCode.ValidationError);

        lock (intent.Sync)
        {
            if (!IsPreviewCurrent(intent) && intent.AcceptedBuildJobId is null &&
                intent.State is not (GuidedIntentState.Failed or GuidedIntentState.Cancelled))
            {
                intent.State = GuidedIntentState.Failed;
                intent.Reason = GuidedIntentReason.PreviewChanged;
                intent.NextAction = GuidedNextAction.Retry;
                intent.ErrorCode = AiProviderErrorCode.ValidationError;
                intent.Retryable = false;
                intent.BuildPlan = null;
                intent.Sequence++;
            }
            return CreateSnapshot(intent, sinceSequence, IsPreviewCurrent(intent));
        }
    }

    internal async Task<object> ExecuteAsync(
        GuidedQuestionCommand payload,
        Action<GuidedIntentSnapshot> progress,
        CancellationToken token)
    {
        if (!Guid.TryParseExact(payload.IntentId, "D", out _))
            return EmptySnapshot(payload.IntentId, payload.SinceSequence ?? 0, GuidedIntentReason.PreviewChanged, AiProviderErrorCode.ValidationError);
        if (payload.Operation == "cancel")
            return Cancel(payload, progress);

        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (payload.Operation == "prepare")
                return await PrepareAsync(payload, progress, token).ConfigureAwait(false);

            var intent = Volatile.Read(ref active);
            if (!IsCurrent(intent, payload.IntentId))
                return EmptySnapshot(payload.IntentId, payload.SinceSequence ?? 0, GuidedIntentReason.PreviewChanged, AiProviderErrorCode.ValidationError);
            if (payload.Operation == "reset")
            {
                await CloseAsync(intent!, token).ConfigureAwait(false);
                return EmptySnapshot(payload.IntentId, payload.SinceSequence ?? 0, GuidedIntentReason.PreviewChanged, AiProviderErrorCode.None);
            }
            if (payload.Operation == "handoff")
            {
                await CloseBudgetAsync(intent!, token).ConfigureAwait(false);
                lock (intent!.Sync) intent.Suspended = true;
                var reason = intent.Session.GetUnresolvedDecisions().FirstOrDefault()?.Reason ?? GuidedIntentReason.EvidenceRequired;
                return PublishState(intent!, GuidedIntentState.AdvancedRequired, reason, GuidedNextAction.ReviewInAdvanced,
                    progress, AiProviderErrorCode.None, retryable: false);
            }
            if (payload.Operation is not ("run" or "answer"))
                return PublishState(intent!, GuidedIntentState.Failed, GuidedIntentReason.InvalidProviderResponse,
                    GuidedNextAction.Retry, progress, AiProviderErrorCode.ValidationError, retryable: false);
            if (intent!.Suspended)
                return Snapshot(intent.Id, payload.SinceSequence ?? 0);
            if (!TryNormalizeOperationId(payload.OperationId, out var operationId))
            {
                if (payload.Operation == "answer")
                    return new GuidedQuestionAnswerResponse(false, false, "", Snapshot(intent.Id), GuidedIntentReason.InvalidProviderResponse);
                return PublishState(intent, GuidedIntentState.Failed, GuidedIntentReason.InvalidProviderResponse,
                    GuidedNextAction.Retry, progress, AiProviderErrorCode.ValidationError, retryable: false);
            }

            var signature = OperationSignature(payload);
            if (TryReadOperation(intent, operationId, signature, out var receipt, out var conflict))
            {
                if (conflict)
                {
                    if (payload.Operation == "answer")
                        return new GuidedQuestionAnswerResponse(false, false, operationId, Snapshot(intent.Id), GuidedIntentReason.InvalidProviderResponse);
                    return Snapshot(intent.Id, payload.SinceSequence ?? 0);
                }
                if (receipt is { Response: GuidedQuestionAnswerResponse answer })
                    return answer with { Duplicate = true, Snapshot = Snapshot(intent.Id, payload.SinceSequence ?? 0) };
                return Snapshot(intent.Id, payload.SinceSequence ?? 0);
            }

            if (intent.Provider.ProviderKind == AiProviderKind.ManagedDeepSeek &&
                intent.Budget?.Status == GuidedBudgetStatus.Refused)
            {
                object refusedResponse = payload.Operation == "answer"
                    ? new GuidedQuestionAnswerResponse(false, false, operationId, Snapshot(intent.Id), GuidedIntentReason.BudgetExhausted)
                    : PublishState(intent, GuidedIntentState.Retryable, GuidedIntentReason.BudgetExhausted,
                        GuidedNextAction.Retry, progress, AiProviderErrorCode.QuotaExhausted, retryable: true);
                CacheOperation(intent, operationId, signature, refusedResponse);
                return refusedResponse;
            }

            object response;
            if (payload.Operation == "answer")
            {
                if (payload.CardRevision is not { } cardRevision || string.IsNullOrWhiteSpace(payload.QuestionId) || string.IsNullOrWhiteSpace(payload.OptionId) ||
                    !intent.Session.TryAnswer(payload.QuestionId, payload.OptionId, cardRevision, out var changed))
                {
                    response = new GuidedQuestionAnswerResponse(false, false, operationId, Snapshot(intent.Id), GuidedIntentReason.EvidenceRequired);
                }
                else if (!changed)
                {
                    response = new GuidedQuestionAnswerResponse(true, true, operationId, Snapshot(intent.Id), GuidedIntentReason.None);
                }
                else
                {
                    var snapshot = await RunWithOperationCancellationAsync(intent, payload, progress, token).ConfigureAwait(false);
                    response = new GuidedQuestionAnswerResponse(true, false, operationId, snapshot);
                }
            }
            else
            {
                response = await RunWithOperationCancellationAsync(intent, payload, progress, token).ConfigureAwait(false);
            }

            CacheOperation(intent, operationId, signature, response);
            return response;
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<object> PrepareAsync(GuidedQuestionCommand payload, Action<GuidedIntentSnapshot> progress, CancellationToken token)
    {
        if (payload.Provider is not { } provider || string.IsNullOrWhiteSpace(provider.ModelId) || preview.Current?.Fingerprint is not { } fingerprint)
            return EmptySnapshot(payload.IntentId, 0, GuidedIntentReason.PreviewChanged, AiProviderErrorCode.ValidationError);
        if (!payload.SharingApproved)
            return EmptySnapshot(payload.IntentId, 0, GuidedIntentReason.ProviderFailure, AiProviderErrorCode.ValidationError);
        if (!(await readiness.CheckAsync(token).ConfigureAwait(false)).Ready)
            return EmptySnapshot(payload.IntentId, 0, GuidedIntentReason.ProviderFailure, AiProviderErrorCode.ValidationError, retryable: true);
        if (IsCurrent(active, payload.IntentId) && active!.Provider == provider)
        {
            if (provider.ProviderKind == AiProviderKind.ManagedDeepSeek && active.Budget?.Status == GuidedBudgetStatus.Refused)
                return await RefreshManagedBudgetAsync(active, progress, token).ConfigureAwait(false);
            return Snapshot(payload.IntentId);
        }

        if (active is { } previous)
            await CloseAsync(previous, token).ConfigureAwait(false);

        var revision = preview.CurrentRevision;
        string? fileScopeId = null;
        if (scopeRegistry is not null)
        {
            try
            {
                var request = preview.ActiveRequest;
                fileScopeId = scopeRegistry.AuthorizeFileScope(request, payload.IntentId).FileScopeId;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                return EmptySnapshot(payload.IntentId, revision, GuidedIntentReason.PreviewChanged, AiProviderErrorCode.ValidationError);
            }
        }

        GuidedBudgetSnapshot? budget = null;
        if (provider.ProviderKind == AiProviderKind.ManagedDeepSeek)
        {
            var quote = await orchestrator.PrepareGuidedBudgetAsync(payload.IntentId, false, token).ConfigureAwait(false);
            budget = new GuidedBudgetSnapshot(
                quote.Succeeded ? GuidedBudgetStatus.Admitted : GuidedBudgetStatus.Refused,
                quote.Summary.EstimatedMicroUsd,
                quote.Summary.RemainingJobs,
                quote.Succeeded ? null : quote.Summary.Reason ?? "managed_budget_refused");
            var delivery = DeliveryMode(provider.ProviderKind, scopeRegistry is not null);
            var intent = new Intent(payload.IntentId, fingerprint, revision, provider, new(), budget, fileScopeId, delivery);
            Volatile.Write(ref active, intent);
            if (!quote.Succeeded)
                return PublishState(intent, GuidedIntentState.Retryable, GuidedIntentReason.BudgetExhausted,
                    GuidedNextAction.Retry, progress, AiProviderErrorCode.QuotaExhausted, retryable: true);
            return Snapshot(intent.Id);
        }

        var personalIntent = new Intent(payload.IntentId, fingerprint, revision, provider, new(), budget, fileScopeId,
            DeliveryMode(provider.ProviderKind, scopeRegistry is not null));
        Volatile.Write(ref active, personalIntent);
        return Snapshot(personalIntent.Id);
    }

    private async Task<GuidedIntentSnapshot> RefreshManagedBudgetAsync(
        Intent intent,
        Action<GuidedIntentSnapshot> progress,
        CancellationToken token)
    {
        var quote = await orchestrator.PrepareGuidedBudgetAsync(intent.Id, false, token).ConfigureAwait(false);
        lock (intent.Sync)
        {
            intent.Budget = ToGuidedBudget(quote.Succeeded, quote.Summary);
            intent.BuildPlan = null;
        }
        return quote.Succeeded
            ? PublishState(intent, GuidedIntentState.Preparing, GuidedIntentReason.None,
                GuidedNextAction.ContinueCheck, progress, AiProviderErrorCode.None, retryable: false)
            : PublishState(intent, GuidedIntentState.Retryable, GuidedIntentReason.BudgetExhausted,
                GuidedNextAction.Retry, progress, AiProviderErrorCode.QuotaExhausted, retryable: true);
    }

    private static GuidedBudgetSnapshot ToGuidedBudget(bool admitted, ManagedBudgetSummary summary) => new(
        admitted ? GuidedBudgetStatus.Admitted : GuidedBudgetStatus.Refused,
        summary.EstimatedMicroUsd,
        summary.RemainingJobs,
        admitted ? null : summary.Reason ?? "managed_budget_refused");

    private async Task<GuidedIntentSnapshot> RunWithOperationCancellationAsync(
        Intent intent,
        GuidedQuestionCommand payload,
        Action<GuidedIntentSnapshot> progress,
        CancellationToken hostToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(hostToken);
        lock (intent.Sync)
        {
            intent.ActiveRun = linked;
            intent.ActiveOperationId = payload.OperationId;
        }
        try
        {
            return await RunAsync(intent, payload, progress, linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested)
        {
            await CloseBudgetAsync(intent, CancellationToken.None).ConfigureAwait(false);
            return PublishState(intent, GuidedIntentState.Cancelled, GuidedIntentReason.Cancelled,
                GuidedNextAction.None, progress, AiProviderErrorCode.Cancelled, retryable: false);
        }
        finally
        {
            lock (intent.Sync)
            {
                if (ReferenceEquals(intent.ActiveRun, linked))
                {
                    intent.ActiveRun = null;
                    intent.ActiveOperationId = null;
                }
            }
        }
    }

}
