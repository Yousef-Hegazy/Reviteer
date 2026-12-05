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

public sealed record ManagedAiGatewayOptions(
    string? ProxyBaseUrl = null,
    bool ManagedInferenceEnabled = false);

public sealed record ManagedBudgetSummary(int? EstimatedMicroUsd, int? RemainingJobs, string? Reason);

public sealed record ManagedSessionCredential(
    string SessionToken,
    string HardwareFingerprintHash,
    string? Email = null,
    string? DisplayName = null);

public interface IManagedSessionCredentialProvider
{
    Task<ManagedSessionCredential?> GetSessionCredentialAsync(CancellationToken cancellationToken);
}

/// <summary>Reads and persists a pilot session provisioned by Reviteer auth, encrypted to the current Windows user.</summary>
public sealed class DefaultManagedSessionCredentialProvider(string? sessionPath = null) : IManagedSessionCredentialProvider
{
    private sealed record StoredSession(
        string SessionToken,
        string HardwareFingerprintHash,
        DateTimeOffset ExpiresAtUtc,
        string? Email = null,
        string? DisplayName = null);
    private static readonly JsonSerializerOptions SessionJson = new(JsonSerializerDefaults.Web);

    public string ResolveSessionPath()
    {
        if (!string.IsNullOrWhiteSpace(sessionPath))
            return sessionPath;
        var envPath = Environment.GetEnvironmentVariable("REVITEER_MANAGED_AI_SESSION_FILE");
        if (!string.IsNullOrWhiteSpace(envPath))
            return envPath;
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Reviteer",
            "managed-session.bin");
    }

    public async Task<ManagedSessionCredential?> GetSessionCredentialAsync(CancellationToken cancellationToken)
    {
        var path = ResolveSessionPath();
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            return null;
        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, true);
            if (stream.Length is <= 0 or > 16384) return null;
            var bytes = new byte[stream.Length];
            await stream.ReadExactlyAsync(bytes, cancellationToken).ConfigureAwait(false);
            var session = JsonSerializer.Deserialize<StoredSession>(OcrSessionTokenProtection.Unprotect(bytes), SessionJson);
            if (session is null || session.ExpiresAtUtc <= DateTimeOffset.UtcNow ||
                string.IsNullOrWhiteSpace(session.SessionToken) || session.SessionToken.Any(char.IsWhiteSpace) ||
                session.HardwareFingerprintHash is not { Length: 64 } ||
                session.HardwareFingerprintHash.Any(value => !char.IsAsciiHexDigitLower(value)))
                return null;
            return new(session.SessionToken, session.HardwareFingerprintHash, session.Email, session.DisplayName);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException
            or System.Security.Cryptography.CryptographicException)
        {
            return null;
        }
    }

    public async Task SaveSessionAsync(
        string sessionToken,
        string hardwareFingerprintHash,
        DateTimeOffset expiresAtUtc,
        CancellationToken cancellationToken,
        string? email = null,
        string? displayName = null)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("DPAPI session storage requires Windows.");

        var path = ResolveSessionPath();
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
            Directory.CreateDirectory(directory);

        var payload = JsonSerializer.Serialize(
            new StoredSession(sessionToken, hardwareFingerprintHash, expiresAtUtc, email, displayName),
            SessionJson);
        var protectedBytes = OcrSessionTokenProtection.Protect(payload);
        await File.WriteAllBytesAsync(path, protectedBytes, cancellationToken).ConfigureAwait(false);
    }

    public void ClearSession()
    {
        var path = ResolveSessionPath();
        if (File.Exists(path))
            File.Delete(path);
    }
}

/// <summary>
/// Server-custody gateway client for Managed DeepSeek inference.
/// Authenticates strictly via short-lived session token + salted hardware fingerprint hash (SEC-01)
/// against the Reviteer HTTPS proxy—never stores or accepts a raw DeepSeek key on the workstation.
/// </summary>
public sealed class ManagedDeepSeekGatewayClient : IAiProviderClient, IDisposable
{
    private readonly ManagedAiGatewayOptions options;
    private readonly HttpClient httpClient;
    private readonly bool ownsHttpClient;
    private readonly TimeSpan requestTimeout;

    [ActivatorUtilitiesConstructor]
    public ManagedDeepSeekGatewayClient(ManagedAiGatewayOptions options)
        : this(options, messageHandler: null, requestTimeout: null)
    {
    }

    public ManagedDeepSeekGatewayClient(
        ManagedAiGatewayOptions? options = null,
        HttpMessageHandler? messageHandler = null,
        TimeSpan? requestTimeout = null)
    {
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

    internal static bool IsAllowedGatewayUrl(string? proxyBaseUrl)
    {
        if (string.IsNullOrWhiteSpace(proxyBaseUrl)
            || !Uri.TryCreate(proxyBaseUrl, UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            return true;

#if DEBUG
        if (string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
            && (string.Equals(uri.Host, "127.0.0.1", StringComparison.OrdinalIgnoreCase)
                || string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }
#endif
        return false;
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
                "Managed DeepSeek inference proxy is not enabled or configured.");
        }

        if (string.IsNullOrWhiteSpace(context.ManagedSessionToken)
            || string.IsNullOrWhiteSpace(context.HardwareFingerprintHash))
        {
            return Fail(
                AiProviderErrorCode.ManagedAuthRequired,
                "Managed AI requires an active signed-in session.");
        }

        var stopwatch = Stopwatch.StartNew();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(requestTimeout);

        var proxyUri = new Uri($"{options.ProxyBaseUrl!.TrimEnd('/')}/v1/ai/chat", UriKind.Absolute);
        var payload = new JsonObject
        {
            ["jobId"] = request.JobId,
            ["model"] = request.ModelId,
            ["maxOutputTokens"] = Math.Clamp(request.MaxOutputTokens, 16, 16_384),
            ["responseFormat"] = request.ResponseFormat == AiResponseFormatKind.JsonObject ? "json_object" : "text"
        };

        var chat = JsonNode.Parse(OpenAiChatProtocolCodec.BuildChatRequestJson(request))!;
        payload["messages"] = chat["messages"]?.DeepClone();
        if (chat["tools"] is { } tools) payload["tools"] = tools.DeepClone();
        payload["attemptId"] = request.AttemptId ?? "1";

        try
        {
            using var httpRequest = new HttpRequestMessage(HttpMethod.Post, proxyUri)
            {
                Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json")
            };
            httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", context.ManagedSessionToken);
            httpRequest.Headers.Add("X-Reviteer-Device-Hash", context.HardwareFingerprintHash);

            using var response = await httpClient
                .SendAsync(httpRequest, HttpCompletionOption.ResponseContentRead, timeoutCts.Token)
                .ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
            stopwatch.Stop();

            if (!response.IsSuccessStatusCode)
            {
                var code = response.StatusCode switch
                {
                    HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => AiProviderErrorCode.ManagedAuthRequired,
                    HttpStatusCode.PaymentRequired => AiProviderErrorCode.QuotaExhausted,
                    HttpStatusCode.TooManyRequests => AiProviderErrorCode.RateLimited,
                    _ => AiProviderErrorCode.NetworkError
                };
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
                ResolvedModelId: request.ModelId,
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
                Message: "Managed DeepSeek inference proxy is not enabled or configured.",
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

    internal async Task<(bool Succeeded, ManagedBudgetSummary Summary)> SendBudgetAsync(
        string operation,
        JsonObject payload,
        AiProviderExecutionContext context,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{options.ProxyBaseUrl!.TrimEnd('/')}/v1/ai/{operation}")
            {
                Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json")
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", context.ManagedSessionToken);
            request.Headers.Add("X-Reviteer-Device-Hash", context.HardwareFingerprintHash);
            using var response = await httpClient.SendAsync(request, timeout.Token).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.NoContent) return (true, new(null, null, null));
            var body = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            var reason = root.TryGetProperty("reason", out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : response.IsSuccessStatusCode ? null : "gateway_rejected";
            return (response.IsSuccessStatusCode, new(
                ReadNullableInt(root, "estimatedMicroUsd"),
                ReadNullableInt(root, "remainingJobs"),
                reason));
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested
            && exception is HttpRequestException or JsonException or OperationCanceledException)
        {
            return (false, new(null, null, "gateway_unavailable"));
        }
    }

    private static int ReadInt(JsonElement value, string key) => ReadNullableInt(value, key) ?? 0;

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

    public void Dispose()
    {
        if (ownsHttpClient)
        {
            httpClient.Dispose();
        }
    }

    public static ManagedAiGatewayOptions ReadOptionsFromEnvironment()
    {
        var url = Environment.GetEnvironmentVariable("REVITEER_MANAGED_AI_PROXY_URL");
        var enabledRaw = Environment.GetEnvironmentVariable("REVITEER_MANAGED_AI_ENABLED");
#if DEBUG
        if (string.IsNullOrWhiteSpace(url) && string.IsNullOrWhiteSpace(enabledRaw))
        {
            return new ManagedAiGatewayOptions("http://127.0.0.1:8787", ManagedInferenceEnabled: true);
        }
#endif
        var enabled = string.Equals(enabledRaw, "1", StringComparison.Ordinal);
        return new ManagedAiGatewayOptions(url, enabled);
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
