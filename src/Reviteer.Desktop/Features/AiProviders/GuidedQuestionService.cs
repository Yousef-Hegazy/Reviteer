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
    public const int OutputLimit = 4096;
    internal const int AttemptLimit = 16;
    private const int SnapshotVersion = 4;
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
        ConversionRequest request,
        string? fileScopeId,
        GuidedDeliveryMode deliveryMode)
    {
        public string Id { get; } = id;
        public string Fingerprint { get; set; } = fingerprint;
        public long PreviewRevision { get; set; } = previewRevision;
        public GuidedQuestionProviderSelection Provider { get; } = provider;
        public ConversionQuestionSession Session { get; } = session;
        public GuidedBudgetSnapshot? Budget { get; set; } = budget;
        public ConversionRequest Request { get; set; } = request;
        public string? FileScopeId { get; set; } = fileScopeId;
        public GuidedDeliveryMode DeliveryMode { get; } = deliveryMode;
        public string? AcceptedBuildJobId { get; set; }
        public GuidedBuildPlanSummary? BuildPlan { get; set; }
        public GuidedSimplifiedRecovery? SimplifiedRecovery { get; set; }
        public GuidedMappingPlan? MappingPlan { get; set; }
        public string? PlanSummary { get; set; }
        public string? SummarySignature { get; set; }
        public GuidedBuildScopeState BuildScope { get; set; } = GuidedBuildScopeState.FullBuildRequired;
        public object Sync { get; } = new();
        public long Sequence { get; set; } = 1;
        public GuidedIntentState State { get; set; } = GuidedIntentState.Preparing;
        public GuidedIntentReason Reason { get; set; }
        public GuidedNextAction NextAction { get; set; } = GuidedNextAction.ContinueCheck;
        public AiProviderErrorCode ErrorCode { get; set; }
        public string? ErrorDetail { get; set; }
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
                var alreadyPublished = intent.State == GuidedIntentState.SimplifiedRecovery &&
                    intent.Reason == GuidedIntentReason.PreviewChanged &&
                    intent.NextAction == GuidedNextAction.ContinueCheck &&
                    intent.ErrorCode == AiProviderErrorCode.None && !intent.Retryable &&
                    intent.BuildPlan is null &&
                    intent.SimplifiedRecovery?.FirstBlocker?.Kind == GuidedRecoveryBlockerKind.PreviewChanged;
                if (!alreadyPublished)
                {
                    intent.State = GuidedIntentState.SimplifiedRecovery;
                    intent.Reason = GuidedIntentReason.PreviewChanged;
                    intent.NextAction = GuidedNextAction.ContinueCheck;
                    intent.ErrorCode = AiProviderErrorCode.None;
                    intent.Retryable = false;
                    intent.BuildPlan = null;
                    intent.SimplifiedRecovery = CreatePreviewChangedRecovery(intent);
                    intent.Sequence++;
                }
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
            if (intent is null || intent.Id != payload.IntentId)
                return EmptySnapshot(payload.IntentId, payload.SinceSequence ?? 0, GuidedIntentReason.PreviewChanged, AiProviderErrorCode.ValidationError);
            if (payload.Operation != "revalidate" && !IsPreviewCurrent(intent))
            {
                var staleSnapshot = Snapshot(intent.Id, payload.SinceSequence ?? 0);
                return payload.Operation == "answer"
                    ? new GuidedQuestionAnswerResponse(false, false, payload.OperationId?.Trim() ?? "", staleSnapshot,
                        GuidedIntentReason.PreviewChanged)
                    : staleSnapshot;
            }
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
            if (payload.Operation is not ("run" or "answer" or "revalidate"))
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

            object response;
            if (payload.Operation == "answer" && !string.IsNullOrWhiteSpace(payload.AnswerText))
            {
                response = await AnswerWithTextAsync(intent, payload, operationId, progress, token).ConfigureAwait(false);
            }
            else if (payload.Operation == "answer")
            {
                var changed = false;
                var invalidNote = payload.Note is { Length: > 600 };
                var accepted = !invalidNote && payload.CardRevision is { } cardRevision && !string.IsNullOrWhiteSpace(payload.QuestionId) &&
                    !string.IsNullOrWhiteSpace(payload.OptionId) &&
                    intent.Session.TryCompleteLocalEvidence(payload.QuestionId, payload.OptionId, cardRevision, payload.Note);
                if (accepted) changed = true;
                if (!accepted && payload.CardRevision is { } answerRevision && !string.IsNullOrWhiteSpace(payload.QuestionId) &&
                    !string.IsNullOrWhiteSpace(payload.OptionId) && !invalidNote)
                {
                    accepted = intent.Session.TryAnswer(payload.QuestionId, payload.OptionId, answerRevision, out changed);
                    if (accepted && changed && !string.IsNullOrWhiteSpace(payload.Note))
                        intent.Session.TryCompleteLocalEvidence(payload.QuestionId, payload.OptionId, answerRevision, payload.Note);
                }

                if (invalidNote || !accepted)
                {
                    response = new GuidedQuestionAnswerResponse(false, false, operationId, Snapshot(intent.Id), GuidedIntentReason.EvidenceRequired);
                }
                else if (!changed)
                {
                    response = new GuidedQuestionAnswerResponse(true, true, operationId, Snapshot(intent.Id), GuidedIntentReason.None);
                }
                else
                {
                    // A confirmed change-mapping / exclude answer is applied as a local override, then the
                    // preview is revalidated so the plan is recomputed from the real result (FLOW-01/02).
                    var (applied, _) = await ApplyAnswerOverrideAsync(intent, payload.QuestionId!, token).ConfigureAwait(false);
                    var runPayload = applied ? payload with { Operation = "revalidate" } : payload;
                    var snapshot = await RunWithOperationCancellationAsync(intent, runPayload, progress, token).ConfigureAwait(false);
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
        var request = preview.ActiveRequest;
        string? fileScopeId = null;
        if (scopeRegistry is not null)
        {
            try
            {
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
            var intent = new Intent(payload.IntentId, fingerprint, revision, provider, new(), budget, request, fileScopeId, delivery);
            Volatile.Write(ref active, intent);
            if (!quote.Succeeded)
                return PublishState(intent, GuidedIntentState.Retryable, GuidedIntentReason.BudgetExhausted,
                    GuidedNextAction.Retry, progress, AiProviderErrorCode.QuotaExhausted, retryable: true);
            return Snapshot(intent.Id);
        }

        var personalIntent = new Intent(payload.IntentId, fingerprint, revision, provider, new(), budget, request, fileScopeId,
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
