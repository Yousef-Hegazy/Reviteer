using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.Json.Nodes;
using Reviteer.Contracts;

namespace Reviteer.Desktop.Features.AiProviders;

[SupportedOSPlatform("windows")]
public sealed partial class AiToolCallingOrchestrator
{
    internal async Task<(bool Succeeded, ManagedBudgetSummary Summary)> PrepareGuidedBudgetAsync(
        string intentId, bool close, CancellationToken cancellationToken)
    {
        if (!close && (readinessService is null ||
            !(await readinessService.CheckAsync(cancellationToken).ConfigureAwait(false)).Ready))
            return (false, new(null, null, "revit_not_ready"));

        if (ResolveClient(AiProviderKind.ManagedDeepSeek) is not ManagedDeepSeekGatewayClient { IsConfigured: true } gateway)
            return (false, new(null, null, "gateway_unconfigured"));

        var session = await managedSessions.GetSessionCredentialAsync(cancellationToken).ConfigureAwait(false);
        var context = new AiProviderExecutionContext(
            AiProviderKind.ManagedDeepSeek, CredentialCustodyMode.ServerCustody, string.Empty,
            managedSessionToken: session?.SessionToken, hardwareFingerprintHash: session?.HardwareFingerprintHash);

        if (close)
            return await gateway.SendBudgetAsync("close", new JsonObject { ["jobId"] = intentId }, context, cancellationToken)
                .ConfigureAwait(false);

        return await gateway.QuoteAndReserveManagedJobAsync(
            intentId, 128_000, ManagedDeepSeekGatewayClient.MaximumManagedOutputTokens,
            GuidedQuestionService.AttemptLimit, context, cancellationToken).ConfigureAwait(false);
    }

    private async Task<AiOrchestrationResult> RunManagedJobAsync(
        AiOrchestrationRequest request,
        AiJobProviderSelection pinned,
        ManagedDeepSeekGatewayClient gateway,
        AiProviderExecutionContext context,
        Stopwatch stopwatch,
        CancellationToken cancellationToken)
    {
        if (!request.ManagedSharingApproved || readinessService is null
            || !(await readinessService.CheckAsync(cancellationToken).ConfigureAwait(false)).Ready)
        {
            return Denied(AiProviderErrorCode.ValidationError, new(null, null, "managed_readiness_or_consent_required"));
        }

        request = request with { AttemptId = request.AttemptId ?? $"managed-{Guid.NewGuid():N}" };
        var maxAttempts = request.ConversionQuestions is { } questions
            ? Math.Clamp(questions.MaxAttempts, 1, 24)
            : Math.Clamp(request.MaxToolRounds, 1, 16);
        var admission = await gateway.QuoteAndReserveManagedJobAsync(
            request.JobId, 128_000, ManagedDeepSeekGatewayClient.MaximumManagedOutputTokens,
            maxAttempts, context, cancellationToken).ConfigureAwait(false);
        request.ManagedBudgetProgress?.Report(admission.Summary);
        if (!admission.Succeeded)
        {
            var code = admission.Summary.Reason is "monthly_allowance_exhausted" or "job_budget_exceeded"
                or "global_budget_exceeded" or "attempt_budget_exceeded" or "managed_job_quote_out_of_policy"
                ? AiProviderErrorCode.QuotaExhausted : AiProviderErrorCode.ValidationError;
            return Denied(code, admission.Summary);
        }

        try
        {
            var result = await RunToolLoopAsync(request, pinned, gateway, context, stopwatch, cancellationToken)
                .ConfigureAwait(false);
            return result with { ManagedBudget = admission.Summary };
        }
        finally
        {
            // A question turn can wait for user input. Keep the bounded reservation for the next turn.
            if (request.ConversionQuestions is null)
            {
                await gateway.SendBudgetAsync("close", new JsonObject { ["jobId"] = request.JobId }, context, CancellationToken.None)
                    .ConfigureAwait(false);
            }
        }

        AiOrchestrationResult Denied(AiProviderErrorCode code, ManagedBudgetSummary summary) =>
            BuildFailedOrchestration(request.JobId, pinned.ProviderKind, pinned.ProfileId, pinned.ModelId,
                pinned.CustodyMode, pinned, [], new AiTokenUsageSummary(0, 0, 0, 0),
                stopwatch.ElapsedMilliseconds, code, summary.Reason ?? "gateway_rejected")
                with
            { ManagedBudget = summary };
    }
}
