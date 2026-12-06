using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;

namespace Reviteer.Desktop.Features.AiProviders;

[SupportedOSPlatform("windows")]
public sealed class AiResponseTrace : IDisposable
{
    private const int MaxTextCharacters = 65_536;
    private const long MaxFileBytes = 8 * 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string optInPath;
    private readonly string logPath;
    private readonly SemaphoreSlim writeGate = new(1, 1);

    public AiResponseTrace(string? directory = null)
    {
        directory ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Reviteer", "Diagnostics", "ai-responses");
        optInPath = Path.Combine(directory, "enabled");
        logPath = Path.Combine(directory, $"responses-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmssfff}-{Environment.ProcessId}.jsonl");
    }

    public async Task RecordAsync(AiChatCompletionRequest request, AiProviderExecutionContext context,
        AiChatCompletionResult result, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested || !File.Exists(optInPath)) return;

        var assistantText = AiCredentialProtector.Redact(result.Message?.Content, context.ApiKey, context.ManagedSessionToken);
        var textTruncated = assistantText.Length > MaxTextCharacters;
        var entry = new
        {
            TimestampUtc = DateTimeOffset.UtcNow,
            request.JobId,
            request.AttemptId,
            Provider = context.ProviderKind.ToString(),
            RequestedModel = request.ModelId,
            ResolvedModel = AiCredentialProtector.Redact(result.ResolvedModelId, context.ApiKey, context.ManagedSessionToken),
            FinishReason = AiCredentialProtector.Redact(result.FinishReason, context.ApiKey, context.ManagedSessionToken),
            result.Succeeded,
            ErrorCode = result.ErrorCode.ToString(),
            ErrorMessage = string.IsNullOrEmpty(result.ErrorMessage)
                ? null
                : AiCredentialProtector.Redact(result.ErrorMessage, context.ApiKey, context.ManagedSessionToken),
            result.Usage,
            result.LatencyMs,
            ToolCallCount = result.Message?.ToolCalls?.Count ?? 0,
            AssistantText = textTruncated ? assistantText[..MaxTextCharacters] : assistantText,
            TextTruncated = textTruncated
        };
        await AppendAsync(JsonSerializer.Serialize(entry, Json) + "\n", cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Records which question content the tolerant parser dropped (invalid items, unknown evidence, overflow).</summary>
    public async Task RecordNoteAsync(string jobId, string? attemptId, IReadOnlyList<string> notes,
        CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested || !File.Exists(optInPath) || notes.Count == 0) return;
        var entry = new { TimestampUtc = DateTimeOffset.UtcNow, JobId = jobId, AttemptId = attemptId, ParserNotes = notes };
        await AppendAsync(JsonSerializer.Serialize(entry, Json) + "\n", cancellationToken).ConfigureAwait(false);
    }

    private async Task AppendAsync(string line, CancellationToken cancellationToken)
    {
        try
        {
            await writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var file = new FileInfo(logPath);
                var existingBytes = file.Exists ? file.Length : 0;
                if (existingBytes + Encoding.UTF8.GetByteCount(line) <= MaxFileBytes)
                    await File.AppendAllTextAsync(logPath, line, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                writeGate.Release();
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            // Capture is optional and must not block a guided review when the local log is unavailable.
        }
    }

    public void Dispose() => writeGate.Dispose();
}
