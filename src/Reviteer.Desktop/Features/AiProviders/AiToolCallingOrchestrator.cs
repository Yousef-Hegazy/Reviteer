using System.Diagnostics;
using System.Runtime.Versioning;
using Reviteer.Contracts;
using Reviteer.Desktop.Features.ScopedMcp;

namespace Reviteer.Desktop.Features.AiProviders;

/// <summary>
/// Coordinates provider-neutral tool calling, job pinning, connection testing, and non-fallback custody boundaries.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed partial class AiToolCallingOrchestrator(
    ProviderProfileStore profileStore,
    AiJobPinRegistry jobPinRegistry,
    IEnumerable<IAiProviderClient> clients,
    IManagedSessionCredentialProvider managedSessions,
    IAiToolExecutor? toolExecutor = null,
    IRevitReadinessService? readinessService = null)
{
    private readonly IReadOnlyList<IAiProviderClient> clients = clients.ToArray();

    public async Task<ProviderConnectionTestResult> TestConnectionAsync(
        TestProviderProfileConnectionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!string.IsNullOrWhiteSpace(request.ProfileId))
        {
            try
            {
                var result = await profileStore.WithDecryptedCredentialAsync(
                    request.ProfileId,
                    async credential =>
                    {
                        var modelId = string.IsNullOrWhiteSpace(request.ModelId)
                            ? credential.ModelId
                            : AiProviderCatalog.ValidateModelId(credential.ProviderKind, request.ModelId);
                        var client = ResolveClient(credential.ProviderKind);
                        var context = new AiProviderExecutionContext(
                            credential.ProviderKind,
                            CredentialCustodyMode.UserDpapi,
                            credential.EndpointBaseUrl,
                            credential.ProfileId,
                            credential.KeyVersion,
                            apiKey: credential.ApiKey);
                        return await client.TestConnectionAsync(context, modelId, cancellationToken).ConfigureAwait(false);
                    },
                    cancellationToken).ConfigureAwait(false);

                await profileStore.RecordTestResultAsync(request.ProfileId, result, cancellationToken).ConfigureAwait(false);
                return result;
            }
            catch (AiProviderValidationException ex)
            {
                return BuildFailedTestResult(
                    request.ProviderKind ?? AiProviderKind.PersonalDeepSeek,
                    request.ModelId ?? AiProviderCatalog.DefaultDeepSeekChatModelId,
                    ex.ErrorCode,
                    ex.Message);
            }
        }

        var kind = request.ProviderKind ?? AiProviderKind.ManagedDeepSeek;
        try
        {
            var modelId = AiProviderCatalog.ValidateModelId(
                kind,
                string.IsNullOrWhiteSpace(request.ModelId) ? AiProviderCatalog.DefaultDeepSeekChatModelId : request.ModelId);
            var client = ResolveClient(kind);

            if (kind == AiProviderKind.ManagedDeepSeek)
            {
                var session = await managedSessions.GetSessionCredentialAsync(cancellationToken).ConfigureAwait(false);
                var context = new AiProviderExecutionContext(
                    AiProviderKind.ManagedDeepSeek,
                    CredentialCustodyMode.ServerCustody,
                    string.Empty,
                    managedSessionToken: session?.SessionToken,
                    hardwareFingerprintHash: session?.HardwareFingerprintHash);
                return await client.TestConnectionAsync(context, modelId, cancellationToken).ConfigureAwait(false);
            }

            var endpoint = AiProviderCatalog.ResolveAndValidateEndpointBaseUrl(kind, request.EndpointBaseUrl);
            var rawKey = AiCredentialProtector.ValidateRawApiKey(request.EphemeralApiKey);
            var personalContext = new AiProviderExecutionContext(
                kind,
                CredentialCustodyMode.UserDpapi,
                endpoint,
                apiKey: rawKey);
            return await client.TestConnectionAsync(personalContext, modelId, cancellationToken).ConfigureAwait(false);
        }
        catch (AiProviderValidationException ex)
        {
            return BuildFailedTestResult(
                kind,
                request.ModelId ?? AiProviderCatalog.DefaultDeepSeekChatModelId,
                ex.ErrorCode,
                ex.Message);
        }
    }

    private async Task<AiOrchestrationResult> ExecuteCoreAsync(
        AiOrchestrationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var stopwatch = Stopwatch.StartNew();

        AiJobProviderSelection pinned;
        try
        {
            pinned = await jobPinRegistry.PinOrVerifyAsync(
                new PinJobProviderRequest(request.JobId, request.ProviderKind, request.ProfileId, request.ModelId),
                cancellationToken).ConfigureAwait(false);
            pinned = await jobPinRegistry.VerifyCurrentProfileKeyAsync(request.JobId, cancellationToken).ConfigureAwait(false);
        }
        catch (AiProviderValidationException ex)
        {
            stopwatch.Stop();
            return BuildFailedOrchestration(
                request.JobId,
                request.ProviderKind,
                request.ProfileId,
                request.ModelId,
                AiProviderCatalog.GetCustodyMode(request.ProviderKind),
                null,
                [],
                new AiTokenUsageSummary(0, 0, 0, 0),
                stopwatch.ElapsedMilliseconds,
                ex.ErrorCode,
                ex.Message);
        }

        // Strict no-fallback dispatch: resolve ONLY the pinned provider client.
        var client = ResolveClient(pinned.ProviderKind);

        if (pinned.CustodyMode == CredentialCustodyMode.ServerCustody)
        {
            var session = await managedSessions.GetSessionCredentialAsync(cancellationToken).ConfigureAwait(false);
            var managedContext = new AiProviderExecutionContext(
                AiProviderKind.ManagedDeepSeek,
                CredentialCustodyMode.ServerCustody,
                string.Empty,
                managedSessionToken: session?.SessionToken,
                hardwareFingerprintHash: session?.HardwareFingerprintHash);
            if (client is ManagedDeepSeekGatewayClient { IsConfigured: true } gateway
                && !string.IsNullOrWhiteSpace(managedContext.ManagedSessionToken)
                && !string.IsNullOrWhiteSpace(managedContext.HardwareFingerprintHash))
            {
                return await RunManagedJobAsync(request, pinned, gateway, managedContext, stopwatch, cancellationToken)
                    .ConfigureAwait(false);
            }

            return await RunToolLoopAsync(request, pinned, client, managedContext, stopwatch, cancellationToken)
                .ConfigureAwait(false);
        }

        return await profileStore.WithDecryptedCredentialAsync(
            pinned.ProfileId!,
            credential =>
            {
                var personalContext = new AiProviderExecutionContext(
                    credential.ProviderKind,
                    CredentialCustodyMode.UserDpapi,
                    credential.EndpointBaseUrl,
                    credential.ProfileId,
                    credential.KeyVersion,
                    apiKey: credential.ApiKey);
                return RunToolLoopAsync(request, pinned, client, personalContext, stopwatch, cancellationToken);
            },
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<AiOrchestrationResult> RunToolLoopAsync(
        AiOrchestrationRequest request,
        AiJobProviderSelection pinned,
        IAiProviderClient client,
        AiProviderExecutionContext context,
        Stopwatch stopwatch,
        CancellationToken cancellationToken)
    {
        var messages = new List<AiChatMessage>(request.Messages);
        var traces = new List<AiExecutedToolTrace>();
        var promptTokens = 0;
        var completionTokens = 0;
        var totalTokens = 0;
        var cachedTokens = 0;
        var maxRounds = Math.Clamp(request.MaxToolRounds, 1, 16);

        try
        {
            for (var round = 0; round < maxRounds; round++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await jobPinRegistry.VerifyCurrentProfileKeyAsync(request.JobId, cancellationToken).ConfigureAwait(false);

                var attemptId = request.AttemptId is null
                    ? round.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    : round == 0 ? request.AttemptId : $"{request.AttemptId}-r{round}";

                var completionRequest = new AiChatCompletionRequest(
                    JobId: request.JobId,
                    ModelId: pinned.ModelId,
                    Messages: messages,
                    Tools: request.Tools,
                    ResponseFormat: request.ResponseFormat,
                    MaxOutputTokens: request.MaxOutputTokens,
                    Temperature: request.Temperature,
                    AttemptId: attemptId);

                var completion = await CompleteTurnAsync(client, completionRequest, context, request.ConversionQuestions, cancellationToken)
                    .ConfigureAwait(false);

                promptTokens += completion.Usage.PromptTokens;
                completionTokens += completion.Usage.CompletionTokens;
                totalTokens += completion.Usage.TotalTokens;
                cachedTokens += completion.Usage.CachedPromptTokens;

                var usageSoFar = new AiTokenUsageSummary(promptTokens, completionTokens, totalTokens, cachedTokens);

                if (!completion.Succeeded || completion.Message is null)
                {
                    stopwatch.Stop();
                    return BuildFailedOrchestration(
                        request.JobId,
                        pinned.ProviderKind,
                        pinned.ProfileId,
                        pinned.ModelId,
                        pinned.CustodyMode,
                        pinned,
                        traces,
                        usageSoFar,
                        stopwatch.ElapsedMilliseconds,
                        completion.ErrorCode,
                        AiCredentialProtector.Redact(completion.ErrorMessage, context.ApiKey, context.ManagedSessionToken));
                }

                messages.Add(completion.Message);
                var calls = completion.Message.ToolCalls;
                if (calls is null || calls.Count == 0)
                {
                    stopwatch.Stop();
                    var telemetry = new AiExecutionTelemetryRecord(
                        request.JobId,
                        pinned.ProviderKind,
                        pinned.ProfileId,
                        pinned.ModelId,
                        pinned.CustodyMode,
                        usageSoFar,
                        traces.Count,
                        stopwatch.ElapsedMilliseconds,
                        true,
                        AiProviderErrorCode.None);

                    return new AiOrchestrationResult(
                        Succeeded: true,
                        Content: request.ConversionQuestions is null
                            ? completion.Message.Content
                            : AiCredentialProtector.Redact(completion.Message.Content, context.ApiKey, context.ManagedSessionToken),
                        PinnedSelection: pinned,
                        ToolTraces: traces,
                        Usage: usageSoFar,
                        Telemetry: telemetry);
                }

                if (toolExecutor is null || (request.ConversionQuestions is not null && request.Tools is not { Count: > 0 }))
                {
                    stopwatch.Stop();
                    return BuildFailedOrchestration(
                        request.JobId,
                        pinned.ProviderKind,
                        pinned.ProfileId,
                        pinned.ModelId,
                        pinned.CustodyMode,
                        pinned,
                        traces,
                        usageSoFar,
                        stopwatch.ElapsedMilliseconds,
                        AiProviderErrorCode.ValidationError,
                        "No tool executor is configured for model tool calls.");
                }

                foreach (var call in calls)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var toolOutput = await toolExecutor.ExecuteToolAsync(request.JobId, call, cancellationToken)
                        .ConfigureAwait(false);
                    var scrubbedOutput = AiCredentialProtector.Redact(toolOutput, context.ApiKey, context.ManagedSessionToken);
                    if (call.ToolName is "reviteer.mapping.apply" or "reviteer_mapping_apply"
                        && request.ConversionQuestions?.RefreshBuildApproval is { } refreshApproval)
                    {
                        scrubbedOutput = TryAttachRefreshedApproval(scrubbedOutput, refreshApproval);
                    }
                    traces.Add(new AiExecutedToolTrace(call.CallId, call.ToolName, Succeeded: true));
                    messages.Add(new AiChatMessage(
                        Role: AiMessageRole.Tool,
                        Content: scrubbedOutput,
                        ToolCallId: call.CallId,
                        ToolName: call.ToolName));
                }
            }

            stopwatch.Stop();
            return BuildFailedOrchestration(
                request.JobId,
                pinned.ProviderKind,
                pinned.ProfileId,
                pinned.ModelId,
                pinned.CustodyMode,
                pinned,
                traces,
                new AiTokenUsageSummary(promptTokens, completionTokens, totalTokens, cachedTokens),
                stopwatch.ElapsedMilliseconds,
                AiProviderErrorCode.ValidationError,
                $"Tool-calling loop exceeded the maximum of {maxRounds} rounds.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            stopwatch.Stop();
            return BuildFailedOrchestration(
                request.JobId,
                pinned.ProviderKind,
                pinned.ProfileId,
                pinned.ModelId,
                pinned.CustodyMode,
                pinned,
                traces,
                new AiTokenUsageSummary(promptTokens, completionTokens, totalTokens, cachedTokens),
                stopwatch.ElapsedMilliseconds,
                AiProviderErrorCode.Cancelled,
                "AI operation was cancelled.");
        }
        catch (AiProviderValidationException ex)
        {
            stopwatch.Stop();
            return BuildFailedOrchestration(
                request.JobId,
                pinned.ProviderKind,
                pinned.ProfileId,
                pinned.ModelId,
                pinned.CustodyMode,
                pinned,
                traces,
                new AiTokenUsageSummary(promptTokens, completionTokens, totalTokens, cachedTokens),
                stopwatch.ElapsedMilliseconds,
                ex.ErrorCode,
                ex.Message);
        }
    }

    private IAiProviderClient ResolveClient(AiProviderKind kind) =>
        clients.FirstOrDefault(c => c.CanHandle(kind))
        ?? throw new InvalidOperationException($"No AI provider client registered for {kind}.");

    private static ProviderConnectionTestResult BuildFailedTestResult(
        AiProviderKind kind,
        string modelId,
        AiProviderErrorCode code,
        string message) =>
        new(
            Succeeded: false,
            ProviderKind: kind,
            CustodyMode: AiProviderCatalog.GetCustodyMode(kind),
            ModelId: modelId,
            VerifiedToolCalling: false,
            VerifiedStructuredJson: false,
            LatencyMs: 0,
            ErrorCode: code,
            Message: message,
            TestedAtUtc: DateTimeOffset.UtcNow.UtcDateTime.ToString("O"));

    private static AiOrchestrationResult BuildFailedOrchestration(
        string jobId,
        AiProviderKind providerKind,
        string? profileId,
        string modelId,
        CredentialCustodyMode custodyMode,
        AiJobProviderSelection? pinned,
        List<AiExecutedToolTrace> traces,
        AiTokenUsageSummary usage,
        long latencyMs,
        AiProviderErrorCode errorCode,
        string message) =>
        new(
            Succeeded: false,
            Content: null,
            PinnedSelection: pinned,
            ToolTraces: traces,
            Usage: usage,
            Telemetry: new AiExecutionTelemetryRecord(
                jobId,
                providerKind,
                profileId,
                modelId,
                custodyMode,
                usage,
                traces.Count,
                latencyMs,
                false,
                errorCode),
            ErrorCode: errorCode,
            ErrorMessage: message);
}
