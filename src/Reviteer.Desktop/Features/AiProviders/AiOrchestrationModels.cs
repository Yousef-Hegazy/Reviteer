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
        ArgumentNullException.ThrowIfNull(toolCall);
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

        if (response.Ok)
        {
            return response.PayloadJson ?? "{}";
        }

        return JsonSerializer.Serialize(new
        {
            ok = false,
            errorCode = response.ErrorCode,
            errorMessage = response.ErrorMessage
        });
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
    bool Succeeded);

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
