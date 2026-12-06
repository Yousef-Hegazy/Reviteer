using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Reviteer.Contracts;
using Reviteer.Standards.Features.PdfImporter;

namespace Reviteer.Desktop.Features.AiProviders;

/// <summary>
/// Server-custody gateway client for Managed DeepSeek inference.
/// Authenticates strictly via short-lived session token + salted hardware fingerprint hash (SEC-01)
/// against the Reviteer HTTPS proxy—never stores or accepts a raw DeepSeek key on the workstation.
/// </summary>
public sealed partial class ManagedDeepSeekGatewayClient : IAiProviderClient, IDisposable
{
    public const int MaximumManagedOutputTokens = 4_096;

    private readonly ManagedAiGatewayOptions options;
    private readonly HttpClient httpClient;
    private readonly bool ownsHttpClient;
    private readonly TimeSpan requestTimeout;
    private readonly ManagedDeviceKeyStore deviceKeys;

    [ActivatorUtilitiesConstructor]
    public ManagedDeepSeekGatewayClient(ManagedAiGatewayOptions options)
        : this(options, messageHandler: null, requestTimeout: null)
    {
    }

    public ManagedDeepSeekGatewayClient(
        ManagedAiGatewayOptions? options = null,
        HttpMessageHandler? messageHandler = null,
        TimeSpan? requestTimeout = null,
        ManagedDeviceKeyStore? deviceKeyStore = null)
    {
        deviceKeys = deviceKeyStore ?? ManagedDeviceKeyStore.Default;
        this.options = options ?? ReadOptionsFromEnvironment();
        this.requestTimeout = requestTimeout ?? TimeSpan.FromSeconds(60);
        if (messageHandler is null)
        {
            var handler = new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
            };
            httpClient = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
            ownsHttpClient = true;
        }
        else
        {
            httpClient = new HttpClient(messageHandler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
            ownsHttpClient = true;
        }
    }

    public bool IsConfigured =>
        options.ManagedInferenceEnabled
        && IsAllowedGatewayUrl(options.ProxyBaseUrl);

    internal static bool IsAllowedGatewayUrl(string? proxyBaseUrl) =>
        IsAllowedGatewayUrl(proxyBaseUrl, ReleasePinnedHosts, DebugOverridesAllowed);

    /// <summary>
    /// Release builds only talk to the pinned gateway host baked in at build time (HS-13); Debug builds also allow
    /// any https host and loopback http so developers can point at a local worker.
    /// </summary>
    public static bool IsAllowedGatewayUrl(string? proxyBaseUrl, IReadOnlyCollection<string>? pinnedHosts, bool allowDevelopmentHosts)
    {
        if (string.IsNullOrWhiteSpace(proxyBaseUrl)
            || !Uri.TryCreate(proxyBaseUrl, UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return allowDevelopmentHosts
                || (pinnedHosts?.Contains(uri.Host, StringComparer.OrdinalIgnoreCase) ?? false);
        }

        return allowDevelopmentHosts
            && string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
            && (string.Equals(uri.Host, "127.0.0.1", StringComparison.OrdinalIgnoreCase)
                || string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase));
    }

    public bool CanHandle(AiProviderKind providerKind) =>
        providerKind == AiProviderKind.ManagedDeepSeek;

    public async Task<AiChatCompletionResult> CompleteAsync(
        AiChatCompletionRequest request,
        AiProviderExecutionContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        if (context.CustodyMode != CredentialCustodyMode.ServerCustody)
        {
            return Fail(AiProviderErrorCode.ValidationError, "Managed DeepSeek requires server custody mode.");
        }

        if (!IsConfigured)
        {
            return Fail(
                AiProviderErrorCode.ManagedProxyUnconfigured,
                "Managed AI is not set up in this build: no gateway URL is configured.");
        }

        if (string.IsNullOrWhiteSpace(context.ManagedSessionToken)
            || string.IsNullOrWhiteSpace(context.HardwareFingerprintHash))
        {
            return Fail(
                AiProviderErrorCode.ManagedAuthRequired,
                "Managed AI requires an active signed-in session.");
        }

        if (string.IsNullOrWhiteSpace(request.AttemptId))
        {
            return Fail(AiProviderErrorCode.ValidationError,
                "Managed AI requires a stable dispatch attempt identifier.");
        }

        if (!rateVersions.TryGetValue(request.JobId, out var rateVersion))
        {
            return Fail(AiProviderErrorCode.ValidationError,
                "Reserve this managed job before dispatching an AI request.");
        }

        var stopwatch = Stopwatch.StartNew();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(requestTimeout);

        var proxyUri = new Uri($"{options.ProxyBaseUrl!.TrimEnd('/')}/v1/ai/chat", UriKind.Absolute);
        var payload = new JsonObject
        {
            ["jobId"] = GatewayJobId(request.JobId),
            ["model"] = request.ModelId,
            ["maxOutputTokens"] = Math.Clamp(request.MaxOutputTokens, 16, MaximumManagedOutputTokens),
            ["responseFormat"] = request.ResponseFormat == AiResponseFormatKind.JsonObject ? "json_object" : "text"
        };

        var chat = JsonNode.Parse(OpenAiChatProtocolCodec.BuildChatRequestJson(request))!;
        payload["messages"] = chat["messages"]?.DeepClone();
        if (chat["tools"] is { } tools) payload["tools"] = tools.DeepClone();
        if (chat["toolChoice"] is { } toolChoice) payload["toolChoice"] = toolChoice.DeepClone();
        payload["attemptId"] = request.AttemptId;
        payload["rateVersion"] = rateVersion;

        try
        {
            var quote = await SendBudgetDetailedAsync("quote", (JsonObject)payload.DeepClone(), context, timeoutCts.Token)
                .ConfigureAwait(false);
            if (!quote.Succeeded)
            {
                return Fail(BudgetFailureCode(quote.Summary.Reason),
                    BudgetFailureMessage(quote.Summary.Reason), stopwatch.ElapsedMilliseconds);
            }

            if (quote.RateVersion != rateVersion || quote.Summary.EstimatedMicroUsd is not { } estimate
                || estimate <= 0 || estimate > ManagedJobCeilingMicroUsd)
            {
                return Fail(AiProviderErrorCode.QuotaExhausted,
                    "The managed AI dispatch exceeds its quoted policy or rate revision.", stopwatch.ElapsedMilliseconds);
            }

            using var httpRequest = new HttpRequestMessage(HttpMethod.Post, proxyUri)
            {
                Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json")
            };
            httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", context.ManagedSessionToken);
            httpRequest.Headers.Add("X-Reviteer-Device-Hash", context.HardwareFingerprintHash);
            await deviceKeys.ApplyProofAsync(httpRequest, context.HardwareFingerprintHash!, "chat", timeoutCts.Token).ConfigureAwait(false);

            using var response = await httpClient
                .SendAsync(httpRequest, HttpCompletionOption.ResponseContentRead, timeoutCts.Token)
                .ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
            stopwatch.Stop();

            if (!response.IsSuccessStatusCode)
            {
                var code = MapGatewayFailure(response.StatusCode, ReadReasonCode(body));
                return Fail(
                    code,
                    ReadDenialReason(body) ?? $"Managed proxy returned HTTP {(int)response.StatusCode}.",
                    stopwatch.ElapsedMilliseconds);
            }

            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            var content = root.TryGetProperty("content", out var contentEl) && contentEl.ValueKind == JsonValueKind.String
                ? contentEl.GetString()
                : null;
            var finishReason = root.TryGetProperty("finishReason", out var finishEl) && finishEl.ValueKind == JsonValueKind.String
                ? finishEl.GetString() ?? "stop"
                : "stop";

            var usage = root.TryGetProperty("usage", out var usageEl) ? usageEl : default;
            var prompt = ReadInt(usage, "promptTokens");
            var completion = ReadInt(usage, "completionTokens");
            var cached = ReadInt(usage, "cachedPromptTokens");
            var actualModel = ReadNullableString(root, "model");
            var settlementStatus = root.TryGetProperty("settlement", out var settlement)
                ? ReadNullableString(settlement, "status")
                : null;
            if (string.IsNullOrWhiteSpace(actualModel) || settlementStatus is not ("settled" or "bypassed"))
            {
                return Fail(AiProviderErrorCode.MalformedResponse,
                    "The managed gateway did not confirm the provider model and settlement.", stopwatch.ElapsedMilliseconds);
            }
            var toolCalls = new List<AiToolCall>();
            if (root.TryGetProperty("toolCalls", out var calls) && calls.ValueKind == JsonValueKind.Array)
            {
                foreach (var call in calls.EnumerateArray())
                {
                    var function = call.GetProperty("function");
                    toolCalls.Add(new AiToolCall(
                        call.GetProperty("id").GetString()!,
                        function.GetProperty("name").GetString()!,
                        function.GetProperty("arguments").GetString()!));
                }
            }

            return new AiChatCompletionResult(
                Succeeded: true,
                Message: new AiChatMessage(AiMessageRole.Assistant, content, toolCalls),
                FinishReason: finishReason,
                Usage: new AiTokenUsageSummary(prompt, completion, prompt + completion, cached),
                ErrorCode: AiProviderErrorCode.None,
                ResolvedModelId: actualModel,
                LatencyMs: stopwatch.ElapsedMilliseconds);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return Fail(AiProviderErrorCode.Timeout, "Managed AI proxy request timed out.", stopwatch.ElapsedMilliseconds);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException or KeyNotFoundException)
        {
            return Fail(
                ex is HttpRequestException ? AiProviderErrorCode.NetworkError : AiProviderErrorCode.MalformedResponse,
                AiCredentialRedactorHelper.SafeMessage(ex.Message, context.ManagedSessionToken),
                stopwatch.ElapsedMilliseconds);
        }
    }

    public async Task<ProviderConnectionTestResult> TestConnectionAsync(
        AiProviderExecutionContext context,
        string modelId,
        CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        if (!IsConfigured)
        {
            return new ProviderConnectionTestResult(
                Succeeded: false,
                ProviderKind: AiProviderKind.ManagedDeepSeek,
                CustodyMode: CredentialCustodyMode.ServerCustody,
                ModelId: modelId,
                VerifiedToolCalling: false,
                VerifiedStructuredJson: false,
                LatencyMs: stopwatch.ElapsedMilliseconds,
                ErrorCode: AiProviderErrorCode.ManagedProxyUnconfigured,
                Message: "Managed AI is not set up in this build: no gateway URL is configured.",
                TestedAtUtc: DateTimeOffset.UtcNow.UtcDateTime.ToString("O"));
        }

        if (string.IsNullOrWhiteSpace(context.ManagedSessionToken)
            || string.IsNullOrWhiteSpace(context.HardwareFingerprintHash))
        {
            return new ProviderConnectionTestResult(
                Succeeded: false,
                ProviderKind: AiProviderKind.ManagedDeepSeek,
                CustodyMode: CredentialCustodyMode.ServerCustody,
                ModelId: modelId,
                VerifiedToolCalling: false,
                VerifiedStructuredJson: false,
                LatencyMs: stopwatch.ElapsedMilliseconds,
                ErrorCode: AiProviderErrorCode.ManagedAuthRequired,
                Message: "Sign in to test Managed DeepSeek availability.",
                TestedAtUtc: DateTimeOffset.UtcNow.UtcDateTime.ToString("O"));
        }

        var result = await SendBudgetAsync("status", new JsonObject(), context, cancellationToken).ConfigureAwait(false);
        stopwatch.Stop();

        return new ProviderConnectionTestResult(
            Succeeded: result.Succeeded,
            ProviderKind: AiProviderKind.ManagedDeepSeek,
            CustodyMode: CredentialCustodyMode.ServerCustody,
            ModelId: modelId,
            VerifiedToolCalling: false,
            VerifiedStructuredJson: false,
            LatencyMs: stopwatch.ElapsedMilliseconds,
            ErrorCode: result.Succeeded ? AiProviderErrorCode.None : AiProviderErrorCode.ManagedAuthRequired,
            Message: result.Succeeded ? "Managed DeepSeek proxy session verified." : result.Summary.Reason,
            TestedAtUtc: DateTimeOffset.UtcNow.UtcDateTime.ToString("O"));
    }

    internal async Task<CloudOcrPageResult> RecognizePageAsync(
        byte[] page, string jobId, int pageCount, int pageNumber, ManagedSessionCredential session, CancellationToken cancellationToken)
    {
        if (!IsConfigured || page.Length is < 24 or > 4_194_304)
            throw new InvalidOperationException("This page cannot be sent for cloud OCR.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(195));
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{options.ProxyBaseUrl!.TrimEnd('/')}/v1/ai/ocr")
        {
            Content = JsonContent.Create(new
            {
                jobId,
                attemptId = $"page-{pageNumber}",
                pageCount,
                cloudConsent = true,
                pageImage = page
            })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.SessionToken);
        request.Headers.Add("X-Reviteer-Device-Hash", session.HardwareFingerprintHash);
        await deviceKeys.ApplyProofAsync(request, session.HardwareFingerprintHash, "ocr", timeout.Token).ConfigureAwait(false);
        try
        {
            using var response = await httpClient.SendAsync(request, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var denial = response.StatusCode switch
                {
                    HttpStatusCode.Unauthorized => "Sign in to Reviteer before using cloud OCR.",
                    HttpStatusCode.PaymentRequired => "The managed OCR allowance or budget has been reached.",
                    _ => "Cloud OCR is unavailable. The local extraction is still available."
                };
                throw new InvalidOperationException(denial);
            }

            using var result = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false));
            var root = result.RootElement;
            if (!root.TryGetProperty("text", out var value) || value.GetString() is not { } text)
                throw new InvalidOperationException("Cloud OCR did not return a readable result.");
            return new(text, ReadNullableInt(root, "remainingJobs"));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("Cloud OCR did not finish. Its page may have been charged.");
        }
    }

    public void Dispose()
    {
        if (ownsHttpClient)
        {
            httpClient.Dispose();
        }
    }

    public static ManagedAiGatewayOptions ReadOptionsFromEnvironment() =>
        ResolveOptions(
            Environment.GetEnvironmentVariable("REVITEER_MANAGED_AI_PROXY_URL"),
            Environment.GetEnvironmentVariable("REVITEER_MANAGED_AI_ENABLED"),
            BakedGatewayUrl,
            DebugOverridesAllowed);

    /// <summary>Environment overrides are honoured only when <paramref name="allowEnvironmentOverride"/> is set (DEBUG).</summary>
    public static ManagedAiGatewayOptions ResolveOptions(
        string? environmentUrl, string? environmentEnabled, string? bakedUrl, bool allowEnvironmentOverride)
    {
        if (allowEnvironmentOverride)
        {
            if (string.IsNullOrWhiteSpace(environmentUrl) && string.IsNullOrWhiteSpace(environmentEnabled))
            {
                return new ManagedAiGatewayOptions("http://127.0.0.1:8787", ManagedInferenceEnabled: true);
            }

            var enabled = string.Equals(environmentEnabled, "1", StringComparison.Ordinal);
            return new ManagedAiGatewayOptions(string.IsNullOrWhiteSpace(environmentUrl) ? bakedUrl : environmentUrl, enabled);
        }

        return new ManagedAiGatewayOptions(bakedUrl, !string.IsNullOrWhiteSpace(bakedUrl));
    }

#if DEBUG
    private const bool DebugOverridesAllowed = true;
#else
    private const bool DebugOverridesAllowed = false;
#endif

    /// <summary>Gateway URL stamped into the assembly by the ManagedAiGatewayDefaultUrl MSBuild property.</summary>
    internal static string? BakedGatewayUrl { get; } = System.Reflection.CustomAttributeExtensions
        .GetCustomAttributes<System.Reflection.AssemblyMetadataAttribute>(typeof(ManagedDeepSeekGatewayClient).Assembly)
        .FirstOrDefault(a => a.Key == "Reviteer.ManagedAiGatewayUrl")?.Value is { Length: > 0 } baked ? baked : null;

    private static IReadOnlyCollection<string>? ReleasePinnedHosts { get; } =
        BakedGatewayUrl is { } url && Uri.TryCreate(url, UriKind.Absolute, out var uri) ? [uri.Host] : null;

    public static AiProviderErrorCode MapGatewayFailure(HttpStatusCode status, string? reason) => reason switch
    {
        "provider_disabled" or "provider_key_missing" or "ocr_rate_unavailable" or "managed_ai_unavailable"
            or "rate_policy_unavailable" => AiProviderErrorCode.ManagedProxyUnconfigured,
        "invalid_chat_request" or "invalid_budget_request" or "invalid_identifier" => AiProviderErrorCode.ValidationError,
        "session_required" or "entitlement_required" => AiProviderErrorCode.ManagedAuthRequired,
        _ => status switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => AiProviderErrorCode.ManagedAuthRequired,
            HttpStatusCode.PaymentRequired => AiProviderErrorCode.QuotaExhausted,
            HttpStatusCode.TooManyRequests => AiProviderErrorCode.RateLimited,
            HttpStatusCode.BadRequest => AiProviderErrorCode.ValidationError,
            _ => AiProviderErrorCode.NetworkError
        }
    };

    private static string? ReadReasonCode(string body)
    {
        try
        {
            using var response = JsonDocument.Parse(body);
            return ReadNullableString(response.RootElement, "reason");
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static AiChatCompletionResult Fail(AiProviderErrorCode code, string message, long latencyMs = 0) =>
        new(
            Succeeded: false,
            Message: null,
            FinishReason: "error",
            Usage: new AiTokenUsageSummary(0, 0, 0, 0),
            ErrorCode: code,
            ErrorMessage: message,
            LatencyMs: latencyMs);
}
