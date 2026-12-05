using System.Diagnostics;
using System.Text.Json;
using Reviteer.Contracts;
using Reviteer.Desktop.Features.ScopedMcp;

namespace Reviteer.Desktop.Features.AiProviders;

public interface IAiToolExecutor
{
    Task<string> ExecuteToolAsync(
        string jobId,
        AiToolCall toolCall,
        CancellationToken cancellationToken);

    async Task<AiToolExecutionOutcome> ExecuteWithOutcomeAsync(
        string jobId,
        AiToolCall toolCall,
        CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        var content = await ExecuteToolAsync(jobId, toolCall, cancellationToken).ConfigureAwait(false);
        stopwatch.Stop();
        return AiToolExecutionOutcome.FromContent(content, stopwatch.ElapsedMilliseconds);
    }
}

public sealed record AiToolExecutionOutcome(
    bool Succeeded,
    string ResultCode,
    string? Content,
    long DurationMs,
    bool Changed = false,
    bool IsTerminal = false)
{
    internal static AiToolExecutionOutcome FromContent(string? content, long durationMs)
    {
        if (string.IsNullOrWhiteSpace(content))
            return new(false, "missing_result", null, durationMs);

        try
        {
            using var document = JsonDocument.Parse(content);
            if (document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty("ok", out var ok) &&
                ok.ValueKind == JsonValueKind.False)
            {
                var code = document.RootElement.TryGetProperty("errorCode", out var errorCode) && errorCode.ValueKind == JsonValueKind.String
                    ? SanitizeCode(errorCode.GetString())
                    : "tool_error";
                return new(false, code, content, durationMs);
            }

            var changed = document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty("changed", out var changedNode) && changedNode.ValueKind == JsonValueKind.True;
            return new(true, "ok", content, durationMs, changed);
        }
        catch (JsonException)
        {
            return new(false, "malformed_result", content, durationMs);
        }
    }

    internal static string SanitizeCode(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "tool_error";
        var code = new string(value.Where(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-' or '.').Take(64).ToArray());
        return code.Length == 0 ? "tool_error" : code;
    }
}

/// <summary>
/// Adapts Reviteer's ScopedMcpToolHost into the provider-neutral tool execution loop.
/// Passes only tool name, JSON arguments, and job-scoped idempotency key—never credentials.
/// </summary>
public sealed class ScopedMcpAiToolExecutor(ScopedMcpToolHost toolHost) : IAiToolExecutor
{
    internal ScopedMcpToolHost ToolHost => toolHost;

    internal static string ToWireToolName(string canonicalName) => canonicalName.Replace('.', '_');
    public async Task<string> ExecuteToolAsync(
        string jobId,
        AiToolCall toolCall,
        CancellationToken cancellationToken)
    {
        var outcome = await ExecuteWithOutcomeAsync(jobId, toolCall, cancellationToken).ConfigureAwait(false);
        return outcome.Content ?? "";
    }

    public async Task<AiToolExecutionOutcome> ExecuteWithOutcomeAsync(
        string jobId,
        AiToolCall toolCall,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(toolCall);
        var stopwatch = Stopwatch.StartNew();
        var resolvedName = toolHost.ListTools()
            .FirstOrDefault(t => string.Equals(t.Name, toolCall.ToolName, StringComparison.Ordinal)
                || string.Equals(ToWireToolName(t.Name), toolCall.ToolName, StringComparison.Ordinal))
            ?.Name ?? toolCall.ToolName;
        var rawIdempotency = $"{jobId}_{toolCall.CallId}"
            .Replace(':', '_')
            .Replace('/', '_')
            .Replace('\\', '_')
            .Replace("..", "_", StringComparison.Ordinal);
        var idempotencyKey = rawIdempotency.Length <= 128 ? rawIdempotency : rawIdempotency[..128];
        var response = await toolHost.InvokeAsync(
            new McpToolCallRequest(resolvedName, toolCall.ArgumentsJson, idempotencyKey),
            cancellationToken).ConfigureAwait(false);
        stopwatch.Stop();

        if (response.Ok)
        {
            if (string.IsNullOrWhiteSpace(response.PayloadJson))
                return new(false, "missing_result", null, stopwatch.ElapsedMilliseconds);
            var outcome = AiToolExecutionOutcome.FromContent(response.PayloadJson, stopwatch.ElapsedMilliseconds);
            return outcome.Succeeded ? outcome : outcome with { ResultCode = "contradictory_tool_result" };
        }

        var content = JsonSerializer.Serialize(new
        {
            ok = false,
            errorCode = response.ErrorCode,
            errorMessage = response.ErrorMessage
        });
        return new(false, AiToolExecutionOutcome.SanitizeCode(response.ErrorCode), content, stopwatch.ElapsedMilliseconds);
    }
}

public sealed record AiOrchestrationRequest(
    string JobId,
    AiProviderKind ProviderKind,
    string? ProfileId,
    string ModelId,
    IReadOnlyList<AiChatMessage> Messages,
    IReadOnlyList<AiToolDefinition>? Tools = null,
    AiResponseFormatKind ResponseFormat = AiResponseFormatKind.Text,
    int MaxOutputTokens = 2048,
    double Temperature = 0.0,
    int MaxToolRounds = 6,
    bool ManagedSharingApproved = false,
    IProgress<ManagedBudgetSummary>? ManagedBudgetProgress = null,
    ConversionQuestionContext? ConversionQuestions = null,
    string? AttemptId = null);

public sealed record AiExecutedToolTrace(
    string CallId,
    string ToolName,
    bool Succeeded,
    string ResultCode = "ok",
    long DurationMs = 0,
    string? AttemptId = null);

public sealed record AiOrchestrationResult(
    bool Succeeded,
    string? Content,
    AiJobProviderSelection? PinnedSelection,
    IReadOnlyList<AiExecutedToolTrace> ToolTraces,
    AiTokenUsageSummary Usage,
    AiExecutionTelemetryRecord Telemetry,
    AiProviderErrorCode ErrorCode = AiProviderErrorCode.None,
    string? ErrorMessage = null,
    ManagedBudgetSummary? ManagedBudget = null,
    IReadOnlyList<ConversionQuestion>? Questions = null,
    bool RequiresAdvancedReview = false);
