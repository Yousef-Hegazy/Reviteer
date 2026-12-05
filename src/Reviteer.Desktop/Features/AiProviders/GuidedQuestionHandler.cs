using System.Runtime.Versioning;
using System.Text.Json;
using Reviteer.Contracts;
using Reviteer.Desktop.Features.ConversionPipeline;
using Reviteer.Desktop.Features.Health;
using Reviteer.Desktop.Features.ScopedMcp;
using Reviteer.Enrichment.Features.ConversionSkills;
using Reviteer.Enrichment.Features.PreflightDiagnostics;

namespace Reviteer.Desktop.Features.AiProviders;

[SupportedOSPlatform("windows")]
public sealed class GuidedQuestionService(
    PreviewSession preview,
    IRevitReadinessService readiness,
    AiToolCallingOrchestrator orchestrator,
    McpScopeRegistry? scopeRegistry = null) : IDisposable
{
    internal const int OutputLimit = 4096;
    internal const int AttemptLimit = 16;
    private readonly SemaphoreSlim gate = new(1);
    private Intent? active;

    public void Dispose() => gate.Dispose();

    internal sealed record Selection(AiProviderKind ProviderKind, string? ProfileId, string ModelId);
    internal sealed record Command(string IntentId, string? Locale, string? QuestionId, string? OptionId,
        Selection? Provider, bool SharingApproved, string? Note);
    private sealed record Intent(string Id, string Fingerprint, Selection Provider, ConversionQuestionSession Session,
        ManagedBudgetSummary? Budget, bool Suspended = false);

    internal object Snapshot(string intentId)
    {
        var intent = Volatile.Read(ref active);
        if (!IsCurrent(intent, intentId))
            return new { current = false };
        return new
        {
            current = true,
            questions = intent!.Session.GetAvailableQuestions(),
            answers = intent.Session.GetAnswers(),
            advanced = intent.Suspended || intent.Session.RequiresAdvancedReview
        };
    }

    internal async Task<object> ExecuteAsync(string operation, Command payload, Action<object> progress, CancellationToken token)
    {
        if (!Guid.TryParseExact(payload.IntentId, "D", out _))
            throw new ArgumentException("Invalid conversion intent.");

        if (operation == "answer")
        {
            var selected = Volatile.Read(ref active);
            return new
            {
                ok = IsCurrent(selected, payload.IntentId) &&
                selected!.Session.Answer(payload.QuestionId ?? "", payload.OptionId ?? "")
            };
        }

        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var intent = active;
            if (operation == "reset")
            {
                if (intent?.Id == payload.IntentId)
                    await CloseAsync(intent, token).ConfigureAwait(false);
                return new { ok = true };
            }

            if (operation == "handoff" && intent?.Id == payload.IntentId)
            {
                if (intent.Provider.ProviderKind == AiProviderKind.ManagedDeepSeek)
                    await orchestrator.PrepareGuidedBudgetAsync(intent.Id, true, token).ConfigureAwait(false);
                Volatile.Write(ref active, intent with { Suspended = true });
                return new { ok = true };
            }

            if (operation == "prepare")
                return await PrepareAsync(payload, token).ConfigureAwait(false);

            if (!IsCurrent(intent, payload.IntentId))
                return new { ok = false, reason = "stale" };

            if (operation == "answer")
                return new { ok = intent!.Session.Answer(payload.QuestionId ?? "", payload.OptionId ?? "") };

            if (intent!.Suspended)
                return new { ok = false, reason = "advanced" };

            return await RunAsync(intent, payload, progress, token).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    private bool IsCurrent(Intent? intent, string id) =>
        intent is not null && intent.Id == id && preview.Current?.Fingerprint == intent.Fingerprint;

    private async Task<object> PrepareAsync(Command payload, CancellationToken token)
    {
        if (payload.Provider is not { } provider || preview.Current?.Fingerprint is not { } fingerprint)
            return new { ok = false, reason = "stale" };
        if (!payload.SharingApproved)
            return new { ok = false, reason = "consent" };
        if (!(await readiness.CheckAsync(token).ConfigureAwait(false)).Ready)
            return new { ok = false, reason = "revit" };
        if (IsCurrent(active, payload.IntentId) && active!.Provider == provider)
            return new { ok = true, budget = active.Budget };

        if (active is { } previous)
            await CloseAsync(previous, token).ConfigureAwait(false);

        ManagedBudgetSummary? budget = null;
        if (provider.ProviderKind == AiProviderKind.ManagedDeepSeek)
        {
            var quote = await orchestrator.PrepareGuidedBudgetAsync(payload.IntentId, false, token).ConfigureAwait(false);
            if (!quote.Succeeded)
                return new { ok = false, reason = "budget", budget = quote.Summary };
            budget = quote.Summary;
        }

        Volatile.Write(ref active, new(payload.IntentId, fingerprint, provider, new(), budget));
        return new { ok = true, budget };
    }

    private async Task<object> RunAsync(Intent intent, Command payload, Action<object> progress, CancellationToken token)
    {
        if (payload.Locale is not ("en" or "ar") || payload.Note is { Length: > 600 } || preview.Current is not { } current)
            return new { ok = false, reason = "stale" };
        if (!(await readiness.CheckAsync(token).ConfigureAwait(false)).Ready)
            return new { ok = false, reason = "revit" };
        if (!IsCurrent(intent, payload.IntentId))
            return new { ok = false, reason = "stale" };

        var evidence = current.Diagnostics
            .Where(item => item.Severity == PreflightSeverity.Amber)
            .GroupBy(item => (
                item.ReasonCode,
                CadLayer: item.ElementId,
                SuggestedCategory: item.SuggestedRemappings.Count > 0 ? item.SuggestedRemappings[0].Category : null,
                Decision: Classify(item)))
            .OrderBy(group => group.Key.Decision)
            .ThenBy(group => group.Key.ReasonCode, StringComparer.Ordinal)
            .ThenBy(group => group.Key.CadLayer, StringComparer.Ordinal)
            .Take(32)
            .Select((group, index) =>
            {
                var count = group.Count();
                var layerPart = string.IsNullOrWhiteSpace(group.Key.CadLayer)
                    ? group.Key.ReasonCode
                    : $"Layer '{group.Key.CadLayer}'";
                var suggestedPart = string.IsNullOrWhiteSpace(group.Key.SuggestedCategory)
                    ? string.Empty
                    : $", suggested: {group.Key.SuggestedCategory}";
                var fact = $"{layerPart} ({count} element{(count == 1 ? "" : "s")}{suggestedPart}) — {group.Key.ReasonCode}";
                if (fact.Length > 300)
                    fact = fact[..300];
                return new ConversionEvidence($"preflight-{index + 1}", group.Key.Decision, fact);
            })
            .ToArray();

        if (evidence.Length == 0 && scopeRegistry is null && string.IsNullOrWhiteSpace(payload.Note))
        {
            if (intent.Provider.ProviderKind == AiProviderKind.ManagedDeepSeek)
                await orchestrator.PrepareGuidedBudgetAsync(intent.Id, true, token).ConfigureAwait(false);
            return new { ok = true, complete = true };
        }

        ConversionRequest? request = null;
        try { request = preview.ActiveRequest; } catch (InvalidOperationException) { }

        var approvedRules = await LoadApprovedRulesAsync(request?.ProfilePath, token).ConfigureAwait(false);
        McpBuildScopeContext? mcpScope = null;
        Func<long, string, string>? refreshApproval = null;
        if (scopeRegistry is not null && request is not null && !string.IsNullOrWhiteSpace(current.Fingerprint))
        {
            var scope = scopeRegistry.AuthorizeFileScope(request);
            var revision = preview.CurrentRevision;
            var approval = scopeRegistry.GrantBuildApproval(
                scope.FileScopeId,
                revision,
                current.Fingerprint,
                allowPartialExport: true);
            var levelNames = current.SemanticModel?.Levels
                .Select(l => l.Name)
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Take(12)
                .ToArray() ?? [];
            var levelSummary = levelNames.Length > 0
                ? $"Levels ({levelNames.Length}): {string.Join(", ", levelNames)}"
                : $"Levels: {current.SemanticModel?.Levels.Count ?? 0}";
            mcpScope = new McpBuildScopeContext(
                scope.FileScopeId,
                revision,
                current.Fingerprint,
                approval.ApprovalToken,
                request.OutputPath,
                levelSummary);
            refreshApproval = (newRev, newFp) => scopeRegistry.GrantBuildApproval(
                scope.FileScopeId,
                newRev,
                newFp,
                allowPartialExport: true).ApprovalToken;
        }

        var context = new ConversionQuestionContext(payload.Locale, evidence, approvedRules, intent.Session,
            Progress: new QuestionProgress(() => progress(Snapshot(intent.Id))),
            MaxAttempts: AttemptLimit, UserNote: payload.Note?.Trim(), McpScope: mcpScope,
            RefreshBuildApproval: refreshApproval);
        var provider = intent.Provider;
        var result = await orchestrator.ExecuteAsync(new AiOrchestrationRequest(
            intent.Id, provider.ProviderKind, provider.ProfileId, provider.ModelId, [],
            MaxOutputTokens: OutputLimit, ManagedSharingApproved: true, ConversionQuestions: context), token)
            .ConfigureAwait(false);

        var noNewQuestions = result.Succeeded && result.Questions is not { Count: > 0 };
        var advanced = result.RequiresAdvancedReview || (noNewQuestions && intent.Session.HasQueuedQuestions);
        var complete = noNewQuestions && !advanced;
        if (complete || advanced)
        {
            // Retain answers and history for the Workspace while releasing the managed reservation.
            if (provider.ProviderKind == AiProviderKind.ManagedDeepSeek)
                await orchestrator.PrepareGuidedBudgetAsync(intent.Id, true, token).ConfigureAwait(false);
        }

        var buildJobId = scopeRegistry?.FindLatestInternalJobId(mcpScope?.FileScopeId);
        return new
        {
            ok = result.Succeeded,
            complete,
            advanced,
            buildJobId,
            reason = result.Succeeded ? null : "inference",
            message = result.Succeeded ? null : result.ErrorMessage
        };
    }

    private async Task CloseAsync(Intent intent, CancellationToken token)
    {
        if (intent.Provider.ProviderKind == AiProviderKind.ManagedDeepSeek)
            await orchestrator.PrepareGuidedBudgetAsync(intent.Id, true, token).ConfigureAwait(false);
        Volatile.Write(ref active, null);
    }

    private sealed class QuestionProgress(Action publish) : IProgress<ConversionQuestion>
    {
        public void Report(ConversionQuestion value) => publish();
    }

    private static async Task<ApprovedConversionRule[]> LoadApprovedRulesAsync(string? profilePath, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(profilePath) || !File.Exists(profilePath))
            return [];
        try
        {
            using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(profilePath, token).ConfigureAwait(false));
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return [];
            var rules = new List<ApprovedConversionRule>();
            if (doc.RootElement.TryGetProperty("layerMappings", out var mappings) && mappings.ValueKind == JsonValueKind.Object)
            {
                foreach (var entry in mappings.EnumerateObject())
                {
                    if (rules.Count >= 24) break;
                    var ruleText = $"Layer '{entry.Name}' -> {entry.Value}";
                    if (ruleText.Length > 300) ruleText = ruleText[..300];
                    rules.Add(new ApprovedConversionRule($"rule-{rules.Count + 1}", ConversionDecision.WallsAndFamilies, ruleText));
                }
            }
            return [.. rules];
        }
        catch (Exception)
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
}

[SupportedOSPlatform("windows")]
public sealed class GuidedQuestionHandler(GuidedQuestionService service) : IProgressIpcRequestHandler
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public string Method => "ai.guidedQuestions";

    public Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken) =>
        HandleAsync(request, static _ => { }, cancellationToken);

    public async Task<IpcResponseEnvelope> HandleAsync(
        IpcRequestEnvelope request, Action<string> reportProgress, CancellationToken cancellationToken)
    {
        using var data = JsonDocument.Parse(request.PayloadJson ?? "{}");
        var operation = data.RootElement.GetProperty("operation").GetString();
        var payload = data.RootElement.Deserialize<GuidedQuestionService.Command>(Json)
            ?? throw new JsonException("Missing conversion intent.");
        object response;
        if (operation == "snapshot")
            response = service.Snapshot(payload.IntentId);
        else if (operation is "prepare" or "run" or "answer" or "reset" or "handoff")
            response = await service.ExecuteAsync(operation, payload, snapshot =>
                reportProgress(JsonSerializer.Serialize(new { method = Method, intentId = payload.IntentId, snapshot }, Json)),
                cancellationToken).ConfigureAwait(false);
        else
            throw new ArgumentException("Unsupported guided conversion operation.");

        return new(request.Id, true, JsonSerializer.Serialize(response, Json));
    }
}
