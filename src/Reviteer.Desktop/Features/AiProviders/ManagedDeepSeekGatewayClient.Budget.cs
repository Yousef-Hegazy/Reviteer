using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Reviteer.Contracts;

namespace Reviteer.Desktop.Features.AiProviders;

public sealed partial class ManagedDeepSeekGatewayClient
{
    private sealed record BudgetResponse(bool Succeeded, ManagedBudgetSummary Summary, string? RateVersion);

    private const int ManagedJobCeilingMicroUsd = 50_000;
    // Cold serverless databases can take ~10-20 s to wake; a short timeout made the first request of the day look like an outage.
    private static readonly TimeSpan BudgetTimeout = TimeSpan.FromSeconds(30);
    private readonly ConcurrentDictionary<string, string> rateVersions = new(StringComparer.Ordinal);
    // The gateway keeps a closed job closed. After a close (cancel, failure) the same logical job reserves under a
    // fresh gateway job id, so a retry never hits job_conflict. Keys are the logical job ids callers use.
    private readonly ConcurrentDictionary<string, int> jobGenerations = new(StringComparer.Ordinal);

    internal string GatewayJobId(string jobId) =>
        jobGenerations.TryGetValue(jobId, out var generation) && generation > 0 ? $"{jobId}-r{generation}" : jobId;

    internal async Task<(bool Succeeded, ManagedBudgetSummary Summary)> SendBudgetAsync(
        string operation,
        JsonObject payload,
        AiProviderExecutionContext context,
        CancellationToken cancellationToken)
    {
        var result = await SendBudgetDetailedAsync(operation, payload, context, cancellationToken).ConfigureAwait(false);
        return (result.Succeeded, result.Summary);
    }

    private async Task<BudgetResponse> SendBudgetDetailedAsync(
        string operation,
        JsonObject payload,
        AiProviderExecutionContext context,
        CancellationToken cancellationToken)
    {
        var first = await SendBudgetOnceAsync(operation, payload, context, cancellationToken).ConfigureAwait(false);
        // The service may still be waking ("AI service is starting, retrying…"): a quote is idempotent, so retry once.
        if (operation == "quote" && !first.Succeeded && first.Summary.Reason == "gateway_timeout"
            && !cancellationToken.IsCancellationRequested)
        {
            return await SendBudgetOnceAsync(operation, payload, context, cancellationToken).ConfigureAwait(false);
        }
        return first;
    }

    private async Task<BudgetResponse> SendBudgetOnceAsync(
        string operation,
        JsonObject payload,
        AiProviderExecutionContext context,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(BudgetTimeout);
        var logicalJobId = payload["jobId"]?.GetValue<string>();
        var sentPayload = (JsonObject)payload.DeepClone();
        if (logicalJobId is not null) sentPayload["jobId"] = GatewayJobId(logicalJobId);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{options.ProxyBaseUrl!.TrimEnd('/')}/v1/ai/{operation}")
            {
                Content = new StringContent(sentPayload.ToJsonString(), Encoding.UTF8, "application/json")
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", context.ManagedSessionToken);
            request.Headers.Add("X-Reviteer-Device-Hash", context.HardwareFingerprintHash);
            await deviceKeys.ApplyProofAsync(request, context.HardwareFingerprintHash!, operation, timeout.Token).ConfigureAwait(false);
            using var response = await httpClient.SendAsync(request, timeout.Token).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.NoContent)
            {
                if (operation == "close" && logicalJobId is not null)
                {
                    rateVersions.TryRemove(logicalJobId, out _);
                    jobGenerations.AddOrUpdate(logicalJobId, 1, static (_, generation) => generation + 1);
                }
                return new(true, new(null, null, null), null);
            }
            var body = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            var reason = root.TryGetProperty("reason", out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : response.IsSuccessStatusCode ? null : "gateway_rejected";
            var rateVersion = ReadNullableString(root, "rateVersion");
            if (response.IsSuccessStatusCode && rateVersion is not null && logicalJobId is not null)
                rateVersions[logicalJobId] = rateVersion;
            return new(response.IsSuccessStatusCode, new(
                ReadNullableInt(root, "estimatedMicroUsd"),
                ReadNullableInt(root, "remainingJobs"),
                reason), rateVersion);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested
            && exception is HttpRequestException or JsonException or OperationCanceledException)
        {
            var timedOut = exception is OperationCanceledException && timeout.IsCancellationRequested;
            return new(false, new(null, null, timedOut ? "gateway_timeout" : "gateway_unavailable"), null);
        }
    }

    public async Task<(bool Succeeded, ManagedBudgetSummary Summary)> QuoteAndReserveManagedJobAsync(
        string jobId,
        int maxInputTokens,
        int maxOutputTokens,
        int maxAttempts,
        AiProviderExecutionContext context,
        CancellationToken cancellationToken)
    {
        var budget = new JsonObject
        {
            ["jobId"] = jobId,
            ["policy"] = "managed-job-v1",
            ["maxInputTokens"] = maxInputTokens,
            ["maxOutputTokens"] = maxOutputTokens,
            ["maxAttempts"] = maxAttempts
        };
        var quote = await SendBudgetDetailedAsync("quote", (JsonObject)budget.DeepClone(), context, cancellationToken)
            .ConfigureAwait(false);
        if (!quote.Succeeded) return (quote.Succeeded, quote.Summary);
        if (quote.Summary.EstimatedMicroUsd is not { } estimate || estimate <= 0
            || estimate > ManagedJobCeilingMicroUsd || string.IsNullOrWhiteSpace(quote.RateVersion))
        {
            return (false, new(quote.Summary.EstimatedMicroUsd, quote.Summary.RemainingJobs,
                "managed_job_quote_out_of_policy"));
        }

        budget["rateVersion"] = quote.RateVersion;
        var reserve = await SendBudgetDetailedAsync("reserve", budget, context, cancellationToken).ConfigureAwait(false);
        if (!reserve.Succeeded) return (reserve.Succeeded, reserve.Summary);
        var reserveRateMatches = reserve.RateVersion == quote.RateVersion;
        if (reserve.Summary.EstimatedMicroUsd != estimate || !reserveRateMatches)
        {
            await SendBudgetAsync("close", new JsonObject { ["jobId"] = jobId }, context, CancellationToken.None)
                .ConfigureAwait(false);
            return (false, new(reserve.Summary.EstimatedMicroUsd, reserve.Summary.RemainingJobs,
                "rate_revision_changed"));
        }
        return (reserve.Succeeded, reserve.Summary);
    }

    private static int ReadInt(JsonElement value, string key) => ReadNullableInt(value, key) ?? 0;

    private static string? ReadNullableString(JsonElement value, string key) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var child)
        && child.ValueKind == JsonValueKind.String ? child.GetString() : null;

    private static AiProviderErrorCode BudgetFailureCode(string? reason) => reason switch
    {
        "monthly_allowance_exhausted" or "job_budget_exceeded" or "global_budget_exceeded"
            or "attempt_budget_exceeded" => AiProviderErrorCode.QuotaExhausted,
        "session_required" or "entitlement_required" => AiProviderErrorCode.ManagedAuthRequired,
        "gateway_unavailable" or "gateway_timeout" or "gateway_error" => AiProviderErrorCode.NetworkError,
        "provider_disabled" or "provider_key_missing" or "managed_ai_unavailable" or "rate_policy_unavailable"
            => AiProviderErrorCode.ManagedProxyUnconfigured,
        "gateway_rejected" => AiProviderErrorCode.NetworkError,
        _ => AiProviderErrorCode.ValidationError
    };

    private static string BudgetFailureMessage(string? reason) => reason switch
    {
        "attempt_budget_exceeded" => "This request exceeds the job's remaining managed AI budget.",
        "rate_revision_changed" => "Managed AI pricing changed. Reopen the job to receive a current quote.",
        "rate_revision_required" => "Get a current managed AI quote before reserving this job.",
        "reservation_required" => "The managed AI reservation has expired or is unavailable.",
        "monthly_allowance_exhausted" => "The managed AI monthly allowance has been reached.",
        "job_budget_exceeded" or "global_budget_exceeded" => "The managed AI budget ceiling has been reached.",
        _ => ReadDenialReasonForReason(reason) ?? "The managed AI gateway rejected this request."
    };

    private static string? ReadDenialReasonForReason(string? reason) => reason switch
    {
        "attempt_already_claimed" => "The gateway has already accepted this inference attempt.",
        "provider_usage_unconfirmed" => "The provider did not confirm usage. The attempt remains budgeted.",
        "provider_key_missing" => "Gateway DEEPSEEK_API_KEY is not configured.",
        "provider_disabled" => "Managed inference is disabled on the gateway.",
        "managed_ai_unavailable" or "rate_policy_unavailable" => "Managed AI pricing is not configured on the gateway.",
        "invalid_chat_request" => "The AI request payload was rejected by the gateway.",
        "invalid_budget_request" => "The managed AI budget request was invalid.",
        "provider_request_failed" or "provider_unavailable" => "The upstream AI provider request failed.",
        "gateway_error" => "The managed AI gateway encountered an unexpected error.",
        "session_required" => "Sign in to Reviteer before using Managed AI.",
        "entitlement_required" => "Your account does not have an active Managed AI plan for this PC.",
        _ => null
    };

    private static string? ReadDenialReason(string body)
    {
        try
        {
            using var response = JsonDocument.Parse(body);
            if (response.RootElement.ValueKind != JsonValueKind.Object
                || !response.RootElement.TryGetProperty("reason", out var reason)
                || reason.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            return reason.GetString() switch
            {
                "attempt_budget_exceeded" => "This request exceeds the job's remaining managed AI budget.",
                "attempt_already_claimed" => "The gateway has already accepted this inference attempt.",
                "reservation_required" => "The managed AI reservation has expired or is unavailable.",
                "provider_usage_unconfirmed" => "The provider did not confirm usage. The attempt remains budgeted.",
                "provider_request_failed" => "The upstream AI provider request failed.",
                "gateway_error" => "The managed AI gateway encountered an unexpected error.",
                "invalid_chat_request" => "The AI request payload was rejected by the gateway.",
                "invalid_budget_request" => "The managed AI budget request was invalid.",
                "invalid_identifier" => "The conversion job or attempt identifier was invalid.",
                "session_required" => "Sign in to Reviteer before using Managed AI.",
                "entitlement_required" => "Your account does not have an active Managed AI plan for this PC.",
                "job_conflict" => "This conversion job reservation conflicted with an earlier attempt. Restart AI review to retry.",
                "ocr_rate_unavailable" => "Cloud OCR pricing is unavailable on the gateway.",
                "provider_key_missing" => "Gateway DEEPSEEK_API_KEY is not configured.",
                "provider_disabled" => "Managed inference is disabled on the gateway (MANAGED_AI_LIVE_ENABLED != 1).",
                "provider_unavailable" => "Managed inference is unavailable.",
                _ => null
            };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static int? ReadNullableInt(JsonElement value, string key) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var child)
        && child.ValueKind == JsonValueKind.Number && child.TryGetInt32(out var number) ? number : null;
}
