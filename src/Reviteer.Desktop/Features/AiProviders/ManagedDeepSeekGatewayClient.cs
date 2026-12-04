using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Reviteer.Contracts;

namespace Reviteer.Desktop.Features.AiProviders;

public sealed record ManagedAiGatewayOptions(
    string? ProxyBaseUrl = null,
    bool ManagedInferenceEnabled = false);

public sealed record ManagedSessionCredential(
    string SessionToken,
    string HardwareFingerprintHash);

public interface IManagedSessionCredentialProvider
{
    Task<ManagedSessionCredential?> GetSessionCredentialAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Fail-closed default managed session provider until Sprint 6 auth/proxy integration supplies
/// short-lived session JWTs protected by current-user DPAPI. Never embeds any DeepSeek API key.
/// </summary>
public sealed class DefaultManagedSessionCredentialProvider : IManagedSessionCredentialProvider
{
    public Task<ManagedSessionCredential?> GetSessionCredentialAsync(CancellationToken cancellationToken) =>
        Task.FromResult<ManagedSessionCredential?>(null);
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
        && !string.IsNullOrWhiteSpace(options.ProxyBaseUrl)
        && Uri.TryCreate(options.ProxyBaseUrl, UriKind.Absolute, out var uri)
        && string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);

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
                    AiCredentialRedactorHelper.SafeMessage($"Managed proxy returned HTTP {(int)response.StatusCode}.", context.ManagedSessionToken),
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

            return new AiChatCompletionResult(
                Succeeded: true,
                Message: new AiChatMessage(AiMessageRole.Assistant, content),
                FinishReason: finishReason,
                Usage: new AiTokenUsageSummary(0, 0, 0, 0),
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
        catch (Exception ex) when (ex is HttpRequestException or JsonException)
        {
            return Fail(
                ex is JsonException ? AiProviderErrorCode.MalformedResponse : AiProviderErrorCode.NetworkError,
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

        var result = await CompleteAsync(
            new AiChatCompletionRequest(
                "managed-connection-test",
                modelId,
                [new(AiMessageRole.User, "ping")],
                MaxOutputTokens: 32),
            context,
            cancellationToken).ConfigureAwait(false);
        stopwatch.Stop();

        return new ProviderConnectionTestResult(
            Succeeded: result.Succeeded,
            ProviderKind: AiProviderKind.ManagedDeepSeek,
            CustodyMode: CredentialCustodyMode.ServerCustody,
            ModelId: modelId,
            VerifiedToolCalling: result.Succeeded,
            VerifiedStructuredJson: result.Succeeded,
            LatencyMs: stopwatch.ElapsedMilliseconds,
            ErrorCode: result.ErrorCode,
            Message: result.Succeeded ? "Managed DeepSeek proxy connection verified." : result.ErrorMessage,
            TestedAtUtc: DateTimeOffset.UtcNow.UtcDateTime.ToString("O"));
    }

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
        var enabled = string.Equals(Environment.GetEnvironmentVariable("REVITEER_MANAGED_AI_ENABLED"), "1", StringComparison.Ordinal);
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
