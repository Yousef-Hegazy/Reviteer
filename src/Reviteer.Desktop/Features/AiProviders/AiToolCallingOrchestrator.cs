using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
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
    IRevitReadinessService? readinessService = null,
    AiResponseTrace? responseTrace = null)
{
    private const int MaxToolErrorRecoveryRounds = 1;
    private const int NarrationForcesFinalTurnChars = 300;

    private readonly IReadOnlyList<IAiProviderClient> clients = clients.ToArray();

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
        var noChangeRounds = new HashSet<string>(StringComparer.Ordinal);
        var toolErrorRoundsUsed = 0;
        // A guided model that starts narrating conclusions beside its tool calls is done investigating: force the JSON turn.
        var narratedInToolTurn = false;

        try
        {
            for (var round = 0; round < maxRounds; round++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await jobPinRegistry.VerifyCurrentProfileKeyAsync(request.JobId, cancellationToken).ConfigureAwait(false);

                if (!AiPayloadBudget.Enforce(messages))
                {
                    stopwatch.Stop();
                    return BuildFailedOrchestration(
                        request.JobId, pinned.ProviderKind, pinned.ProfileId, pinned.ModelId, pinned.CustodyMode, pinned,
                        traces, new AiTokenUsageSummary(promptTokens, completionTokens, totalTokens, cachedTokens),
                        stopwatch.ElapsedMilliseconds, AiProviderErrorCode.ValidationError,
                        "AI request exceeds the maximum payload size.");
                }
                var inputEstimate = EstimateDispatchTokens(messages, request.Tools);
                var outputLimit = Math.Clamp(request.MaxOutputTokens, 1, 16384);
                var dispatchNumber = round + 1;
                var questions = request.ConversionQuestions;
                var attemptCap = questions is null ? 0 : Math.Clamp(questions.MaxAttempts, 1, 24);
                if (questions is not null && !questions.Session.TryBeginDispatch(
                    inputEstimate,
                    outputLimit,
                    questions.InputTokenBudget,
                    questions.OutputTokenBudget,
                    attemptCap,
                    out dispatchNumber))
                {
                    var attemptsUsedUp = questions.Session.IsAttemptLimitReached(attemptCap);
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
                        attemptsUsedUp ? AiProviderErrorCode.AttemptLimitReached : AiProviderErrorCode.QuotaExhausted,
                        attemptsUsedUp
                            ? "Conversion question attempt limit reached before provider call."
                            : "Conversion question dispatch budget exhausted before provider call.");
                }

                var attemptId = request.AttemptId is null
                    ? dispatchNumber.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    : $"{request.AttemptId}-d{dispatchNumber}";

                // JSON mode never rides along with tools: tool turns are plain text and the final no-tool turn
                // (forced on the last round for guided questions) carries the strict JSON response format.
                var forceFinalTurn = questions is not null && request.Tools is { Count: > 0 } && (round == maxRounds - 1 || narratedInToolTurn);
                var turnTools = forceFinalTurn ? null : request.Tools;
                // The question request is Text while tools ride along, so the forced final turn must opt into JSON itself.
                var turnFormat = forceFinalTurn && questions!.Phase == ConversionAiPhase.Questions
                    ? AiResponseFormatKind.JsonObject
                    : turnTools is { Count: > 0 } && request.ResponseFormat == AiResponseFormatKind.JsonObject
                        ? AiResponseFormatKind.Text
                        : request.ResponseFormat;
                var completionRequest = new AiChatCompletionRequest(
                    JobId: request.JobId,
                    ModelId: pinned.ModelId,
                    Messages: messages,
                    Tools: turnTools,
                    ResponseFormat: turnFormat,
                    MaxOutputTokens: request.MaxOutputTokens,
                    Temperature: request.Temperature,
                    AttemptId: attemptId);

                var completion = await CompleteTurnAsync(client, completionRequest, context, request.ConversionQuestions, cancellationToken)
                    .ConfigureAwait(false);
                if (responseTrace is not null && request.ConversionQuestions is not null)
                    await responseTrace.RecordAsync(completionRequest, context, completion, cancellationToken).ConfigureAwait(false);
                await RecordQuestionDiagnosticsAsync(request.JobId, attemptId, questions, cancellationToken).ConfigureAwait(false);

                questions?.Session.CompleteDispatch(
                    questions.Locale,
                    IsNativeQuestionStream(request, client) ? "stream" : "batch",
                    completion.Usage,
                    inputEstimate,
                    outputLimit);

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

                if (completion.FinishReason.Equals("length", StringComparison.OrdinalIgnoreCase))
                {
                    stopwatch.Stop();
                    return BuildFailedOrchestration(
                        request.JobId, pinned.ProviderKind, pinned.ProfileId, pinned.ModelId, pinned.CustodyMode, pinned,
                        traces, usageSoFar, stopwatch.ElapsedMilliseconds, AiProviderErrorCode.IncompleteResponse,
                        "Provider response reached the output limit before completing the guided result.");
                }
                if (completion.FinishReason.Equals("content_filter", StringComparison.OrdinalIgnoreCase) ||
                    completion.FinishReason.Equals("safety", StringComparison.OrdinalIgnoreCase))
                {
                    stopwatch.Stop();
                    return BuildFailedOrchestration(
                        request.JobId, pinned.ProviderKind, pinned.ProfileId, pinned.ModelId, pinned.CustodyMode, pinned,
                        traces, usageSoFar, stopwatch.ElapsedMilliseconds, AiProviderErrorCode.ProviderContentFiltered,
                        "Provider withheld the response due to its content policy.");
                }

                messages.Add(completion.Message);
                var calls = completion.Message.ToolCalls;
                narratedInToolTurn = questions is not null && calls is { Count: > 0 } &&
                    (completion.Message.Content?.Length ?? 0) > NarrationForcesFinalTurnChars;
                if (calls is null || calls.Count == 0)
                {
                    // An empty guided answer is the model's valid "no new questions" result, not a failure.
                    if (completion.FinishReason.Equals("tool_calls", StringComparison.OrdinalIgnoreCase))
                    {
                        stopwatch.Stop();
                        return BuildFailedOrchestration(
                            request.JobId, pinned.ProviderKind, pinned.ProfileId, pinned.ModelId, pinned.CustodyMode, pinned,
                            traces, usageSoFar, stopwatch.ElapsedMilliseconds, AiProviderErrorCode.ToolResultMissing,
                            "Provider indicated a tool or guided result but no complete result was present.");
                    }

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

                if (!completion.FinishReason.Equals("tool_calls", StringComparison.OrdinalIgnoreCase) &&
                    !completion.FinishReason.Equals("function_call", StringComparison.OrdinalIgnoreCase))
                {
                    stopwatch.Stop();
                    return BuildFailedOrchestration(
                        request.JobId, pinned.ProviderKind, pinned.ProfileId, pinned.ModelId, pinned.CustodyMode, pinned,
                        traces, usageSoFar, stopwatch.ElapsedMilliseconds, AiProviderErrorCode.ToolResultMissing,
                        "Provider returned tool calls with a contradictory finish status.");
                }

                var roundSignature = new StringBuilder();
                var roundChanged = false;
                var roundHadToolError = false;
                var seenCallIds = new HashSet<string>(StringComparer.Ordinal);
                foreach (var call in calls)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (string.IsNullOrWhiteSpace(call.CallId) || !seenCallIds.Add(call.CallId) ||
                        string.IsNullOrWhiteSpace(call.ToolName) || !IsToolCallAllowed(request.Tools, call.ToolName))
                    {
                        stopwatch.Stop();
                        return BuildFailedOrchestration(
                            request.JobId, pinned.ProviderKind, pinned.ProfileId, pinned.ModelId, pinned.CustodyMode, pinned,
                            traces, usageSoFar, stopwatch.ElapsedMilliseconds, AiProviderErrorCode.ToolBlocked,
                            "Provider requested an unknown or unavailable tool.");
                    }

                    try
                    {
                        using var args = JsonDocument.Parse(call.ArgumentsJson);
                        if (args.RootElement.ValueKind != JsonValueKind.Object)
                            throw new JsonException("Tool arguments must be an object.");
                    }
                    catch (JsonException)
                    {
                        stopwatch.Stop();
                        return BuildFailedOrchestration(
                            request.JobId, pinned.ProviderKind, pinned.ProfileId, pinned.ModelId, pinned.CustodyMode, pinned,
                            traces, usageSoFar, stopwatch.ElapsedMilliseconds, AiProviderErrorCode.ToolResultMissing,
                            "Provider returned malformed tool arguments.");
                    }

                    var outcome = await toolExecutor.ExecuteWithOutcomeAsync(request.JobId, call, cancellationToken)
                        .ConfigureAwait(false);
                    traces.Add(new AiExecutedToolTrace(
                        call.CallId,
                        call.ToolName,
                        outcome.Succeeded,
                        AiToolExecutionOutcome.SanitizeCode(outcome.ResultCode),
                        Math.Clamp(outcome.DurationMs, 0, 600_000),
                        attemptId));
                    CaptureMappingProposals(request, call, outcome);

                    var toolFailed = !outcome.Succeeded || string.IsNullOrWhiteSpace(outcome.Content);
                    if (toolFailed)
                    {
                        var hardBlock = outcome.ResultCode is "blocked" or "tool_blocked";
                        var firstErrorInRound = !roundHadToolError;
                        if (hardBlock || (firstErrorInRound && toolErrorRoundsUsed >= MaxToolErrorRecoveryRounds))
                        {
                            stopwatch.Stop();
                            var toolError = outcome.ResultCode switch
                            {
                                "missing_result" => AiProviderErrorCode.ToolResultMissing,
                                "malformed_result" or "contradictory_tool_result" => AiProviderErrorCode.ToolResultMissing,
                                "blocked" or "tool_blocked" => AiProviderErrorCode.ToolBlocked,
                                _ => AiProviderErrorCode.ToolExecutionFailed
                            };
                            return BuildFailedOrchestration(
                                request.JobId, pinned.ProviderKind, pinned.ProfileId, pinned.ModelId, pinned.CustodyMode, pinned,
                                traces, usageSoFar, stopwatch.ElapsedMilliseconds, toolError,
                                $"Tool '{call.ToolName}' returned {AiToolExecutionOutcome.SanitizeCode(outcome.ResultCode)}.");
                        }

                        if (firstErrorInRound)
                        {
                            toolErrorRoundsUsed++;
                            roundHadToolError = true;
                        }

                        // Give the model the error so it can correct itself once instead of ending the whole run.
                        var errorBody = JsonSerializer.Serialize(new
                        {
                            ok = false,
                            error = AiToolExecutionOutcome.SanitizeCode(outcome.ResultCode),
                            message = AiPayloadBudget.TruncateUtf8(
                                AiCredentialProtector.Redact(outcome.Content ?? "", context.ApiKey, context.ManagedSessionToken), 2048)
                        });
                        roundSignature.Append(call.ToolName).Append("\nerror\n");
                        messages.Add(new AiChatMessage(
                            Role: AiMessageRole.Tool,
                            Content: errorBody,
                            ToolCallId: call.CallId,
                            ToolName: call.ToolName));
                        continue;
                    }

                    var scrubbedOutput = AiPayloadBudget.TruncateUtf8(
                        AiCredentialProtector.Redact(outcome.Content, context.ApiKey, context.ManagedSessionToken),
                        AiPayloadBudget.MaxToolResultBytes);
                    roundSignature.Append(call.ToolName).Append('\n')
                        .Append(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(call.ArgumentsJson)))).Append('\n')
                        .Append(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scrubbedOutput)))).Append('\n');
                    roundChanged |= outcome.Changed;
                    messages.Add(new AiChatMessage(
                        Role: AiMessageRole.Tool,
                        Content: scrubbedOutput,
                        ToolCallId: call.CallId,
                        ToolName: call.ToolName));
                }

                var roundKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(roundSignature.ToString())));
                if (!roundChanged && !noChangeRounds.Add(roundKey))
                {
                    stopwatch.Stop();
                    return BuildFailedOrchestration(
                        request.JobId, pinned.ProviderKind, pinned.ProfileId, pinned.ModelId, pinned.CustodyMode, pinned,
                        traces, usageSoFar, stopwatch.ElapsedMilliseconds, AiProviderErrorCode.ToolLoopDetected,
                        "Provider repeated the same no-change tool round.");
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
                request.ConversionQuestions is null ? AiProviderErrorCode.ToolLoopDetected : AiProviderErrorCode.AttemptLimitReached,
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

    private static int EstimateDispatchTokens(IReadOnlyList<AiChatMessage> messages, IReadOnlyList<AiToolDefinition>? tools)
    {
        long bytes = 0;
        foreach (var message in messages)
        {
            bytes += Encoding.UTF8.GetByteCount(message.Role.ToString());
            bytes += Encoding.UTF8.GetByteCount(message.Content ?? "");
            if (message.ToolCalls is null) continue;
            foreach (var call in message.ToolCalls)
            {
                bytes += Encoding.UTF8.GetByteCount(call.ToolName ?? "");
                bytes += Encoding.UTF8.GetByteCount(call.ArgumentsJson ?? "");
            }
        }
        if (tools is not null)
        {
            foreach (var tool in tools)
            {
                bytes += Encoding.UTF8.GetByteCount(tool.Name);
                bytes += Encoding.UTF8.GetByteCount(tool.Description);
                bytes += Encoding.UTF8.GetByteCount(tool.ParametersSchema.GetRawText());
            }
        }

        return (int)Math.Clamp((bytes + 3) / 4 + 64, 64, int.MaxValue);
    }

    private static bool IsNativeQuestionStream(AiOrchestrationRequest request, IAiProviderClient client) =>
        request.ConversionQuestions is { PreferStreaming: true } &&
        request.Tools is not { Count: > 0 } &&
        request.ProviderKind != AiProviderKind.ManagedDeepSeek &&
        client is OpenAiCompatibleProviderClient;

    private static bool IsToolCallAllowed(IReadOnlyList<AiToolDefinition>? tools, string toolName) =>
        tools is { Count: > 0 } && tools.Any(tool => string.Equals(tool.Name, toolName, StringComparison.Ordinal));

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
