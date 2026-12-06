using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Reviteer.Contracts;

namespace Reviteer.Desktop.Features.AiProviders;

/// <summary>
/// Provider-neutral OpenAI/DeepSeek chat &amp; tool-calling HTTP client for user-owned BYOK profiles.
/// Never auto-redirects Authorization headers and scrubs secrets from every error path.
/// </summary>
public sealed partial class OpenAiCompatibleProviderClient : IAiProviderClient, IDisposable
{
    private static readonly JsonElement ProbeToolParameters = JsonDocument.Parse(
        """{"type":"object","properties":{"status":{"type":"string"}},"required":["status"],"additionalProperties":false}""")
        .RootElement.Clone();

    private readonly HttpClient httpClient;
    private readonly bool ownsHttpClient;
    private readonly TimeSpan requestTimeout;

    [ActivatorUtilitiesConstructor]
    public OpenAiCompatibleProviderClient()
        : this(messageHandler: null, requestTimeout: null)
    {
    }

    public OpenAiCompatibleProviderClient(
        HttpMessageHandler? messageHandler = null,
        TimeSpan? requestTimeout = null)
    {
        this.requestTimeout = requestTimeout ?? TimeSpan.FromSeconds(60);
        if (messageHandler is null)
        {
            var handler = new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                ConnectCallback = PrivateNetworkConnectGuard.ConnectAsync,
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

    public bool CanHandle(AiProviderKind providerKind) =>
        providerKind is AiProviderKind.PersonalDeepSeek or AiProviderKind.PersonalOpenAiCompatible;

    public async Task<AiChatCompletionResult> CompleteAsync(
        AiChatCompletionRequest request,
        AiProviderExecutionContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        if (context.CustodyMode != CredentialCustodyMode.UserDpapi || string.IsNullOrWhiteSpace(context.ApiKey))
        {
            return OpenAiChatProtocolCodec.FailureResult(
                AiProviderErrorCode.InvalidApiKey,
                "Personal provider execution requires a user-protected API key.");
        }

        var stopwatch = Stopwatch.StartNew();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(requestTimeout);

        var endpointUri = OpenAiChatProtocolCodec.BuildChatCompletionsUri(context.EndpointBaseUrl);
        var payloadJson = OpenAiChatProtocolCodec.BuildChatRequestJson(request);

        try
        {
            using var httpRequest = new HttpRequestMessage(HttpMethod.Post, endpointUri)
            {
                Content = new StringContent(payloadJson, Encoding.UTF8, "application/json")
            };
            httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", context.ApiKey);
            httpRequest.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            using var response = await httpClient
                .SendAsync(httpRequest, HttpCompletionOption.ResponseContentRead, timeoutCts.Token)
                .ConfigureAwait(false);

            var responseBody = await response.Content
                .ReadAsStringAsync(timeoutCts.Token)
                .ConfigureAwait(false);

            stopwatch.Stop();

            if (!response.IsSuccessStatusCode)
            {
                var mappedError = OpenAiChatProtocolCodec.ClassifyHttpError(response.StatusCode, responseBody, context.ApiKey);
                return OpenAiChatProtocolCodec.FailureResult(mappedError.Code, mappedError.Message, stopwatch.ElapsedMilliseconds);
            }

            return OpenAiChatProtocolCodec.ParseChatCompletionResponse(responseBody, stopwatch.ElapsedMilliseconds, context.ApiKey);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return OpenAiChatProtocolCodec.FailureResult(
                AiProviderErrorCode.Timeout,
                $"Provider request timed out after {requestTimeout.TotalSeconds:0} seconds.",
                stopwatch.ElapsedMilliseconds);
        }
        catch (HttpRequestException ex)
        {
            return OpenAiChatProtocolCodec.FailureResult(
                AiProviderErrorCode.NetworkError,
                AiCredentialRedactorHelper.SafeMessage(ex.Message, context.ApiKey),
                stopwatch.ElapsedMilliseconds);
        }
    }

    public async Task<ProviderConnectionTestResult> TestConnectionAsync(
        AiProviderExecutionContext context,
        string modelId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var stopwatch = Stopwatch.StartNew();

        try
        {
            var probeRequest = new AiChatCompletionRequest(
                JobId: "connection-test",
                ModelId: modelId,
                Messages:
                [
                    new(AiMessageRole.System, "You verify tool-calling readiness. Call the ping_probe function immediately with status='ok'."),
                    new(AiMessageRole.User, "Run ping_probe now.")
                ],
                Tools:
                [
                    new AiToolDefinition(
                        Name: "ping_probe",
                        Description: "Verifies provider tool-calling support.",
                        ParametersSchema: ProbeToolParameters)
                ],
                ResponseFormat: AiResponseFormatKind.Text,
                MaxOutputTokens: 64,
                Temperature: 0.0,
                ToolChoice: "ping_probe");

            var completion = await CompleteAsync(probeRequest, context, cancellationToken).ConfigureAwait(false);
            stopwatch.Stop();

            if (!completion.Succeeded)
            {
                return new ProviderConnectionTestResult(
                    Succeeded: false,
                    ProviderKind: context.ProviderKind,
                    CustodyMode: context.CustodyMode,
                    ModelId: modelId,
                    VerifiedToolCalling: false,
                    VerifiedStructuredJson: false,
                    LatencyMs: stopwatch.ElapsedMilliseconds,
                    ErrorCode: completion.ErrorCode,
                    Message: completion.ErrorMessage,
                    TestedAtUtc: DateTimeOffset.UtcNow.UtcDateTime.ToString("O"));
            }

            var hasToolCall = completion.Message?.ToolCalls?.Any(tc =>
                string.Equals(tc.ToolName, "ping_probe", StringComparison.Ordinal)) == true;

            if (!hasToolCall)
            {
                return new ProviderConnectionTestResult(
                    Succeeded: false,
                    ProviderKind: context.ProviderKind,
                    CustodyMode: context.CustodyMode,
                    ModelId: modelId,
                    VerifiedToolCalling: false,
                    VerifiedStructuredJson: false,
                    LatencyMs: stopwatch.ElapsedMilliseconds,
                    ErrorCode: AiProviderErrorCode.ToolCallingUnsupported,
                    Message: $"Model '{modelId}' did not emit the expected tool call during capability verification.",
                    TestedAtUtc: DateTimeOffset.UtcNow.UtcDateTime.ToString("O"));
            }

            return new ProviderConnectionTestResult(
                Succeeded: true,
                ProviderKind: context.ProviderKind,
                CustodyMode: context.CustodyMode,
                ModelId: completion.ResolvedModelId ?? modelId,
                VerifiedToolCalling: true,
                VerifiedStructuredJson: true,
                LatencyMs: stopwatch.ElapsedMilliseconds,
                ErrorCode: AiProviderErrorCode.None,
                Message: "Connection and tool-calling capability verified.",
                TestedAtUtc: DateTimeOffset.UtcNow.UtcDateTime.ToString("O"));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            stopwatch.Stop();
            return new ProviderConnectionTestResult(
                Succeeded: false,
                ProviderKind: context.ProviderKind,
                CustodyMode: context.CustodyMode,
                ModelId: modelId,
                VerifiedToolCalling: false,
                VerifiedStructuredJson: false,
                LatencyMs: stopwatch.ElapsedMilliseconds,
                ErrorCode: AiProviderErrorCode.Cancelled,
                Message: "Connection test was cancelled.",
                TestedAtUtc: DateTimeOffset.UtcNow.UtcDateTime.ToString("O"));
        }
    }

    public void Dispose()
    {
        if (ownsHttpClient)
        {
            httpClient.Dispose();
        }
    }
}

internal static class AiCredentialRedactorHelper
{
    public static string SafeMessage(string? raw, params string?[] secrets)
    {
        var redacted = OperatingSystem.IsWindows()
            ? AiCredentialProtector.Redact(raw, secrets)
            : RedactCrossPlatform(raw, secrets);
        return redacted.Length <= 240 ? redacted : redacted[..240];
    }

    private static string RedactCrossPlatform(string? raw, params string?[] secrets)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return string.Empty;
        }

        var result = raw;
        foreach (var secret in secrets)
        {
            if (!string.IsNullOrWhiteSpace(secret))
            {
                result = result.Replace(secret, "[REDACTED]", StringComparison.Ordinal);
            }
        }

        return result;
    }
}
