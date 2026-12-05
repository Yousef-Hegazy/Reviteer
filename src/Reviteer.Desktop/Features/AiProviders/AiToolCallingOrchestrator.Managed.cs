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

        var committed = new JsonObject { ["jobId"] = intentId };
        if (!close)
        {
            committed["maxInputTokens"] = 32_768;
            committed["maxOutputTokens"] = GuidedQuestionService.OutputLimit;
            committed["maxAttempts"] = GuidedQuestionService.AttemptLimit;
        }

        return await gateway.SendBudgetAsync(close ? "close" : "reserve", committed, context, cancellationToken)
            .ConfigureAwait(false);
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

        var reservation = new JsonObject
        {
            ["jobId"] = request.JobId,
            ["maxInputTokens"] = 32_768,
            ["maxOutputTokens"] = Math.Clamp(request.MaxOutputTokens, 16, 16_384),
            ["maxAttempts"] = request.ConversionQuestions is { } questions
                ? Math.Clamp(questions.MaxAttempts, 1, 24)
                : Math.Clamp(request.MaxToolRounds, 1, 12)
        };
        var admission = await gateway.SendBudgetAsync("reserve", reservation, context, cancellationToken).ConfigureAwait(false);
        request.ManagedBudgetProgress?.Report(admission.Summary);
        if (!admission.Succeeded)
        {
            var code = admission.Summary.Reason is "monthly_allowance_exhausted" or "job_budget_exceeded"
                or "global_budget_exceeded" ? AiProviderErrorCode.QuotaExhausted : AiProviderErrorCode.ValidationError;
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
