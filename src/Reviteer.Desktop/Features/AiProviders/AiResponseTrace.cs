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
    public static readonly TimeSpan RetentionAge = TimeSpan.FromDays(7);
    public const int RetentionMaxFiles = 20;
    private readonly string directory;
    private readonly string optInPath;
    private readonly string logPath;
    private readonly SemaphoreSlim writeGate = new(1, 1);

    public AiResponseTrace(string? directory = null)
    {
        directory ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Reviteer", "Diagnostics", "ai-responses");
        this.directory = directory;
        optInPath = Path.Combine(directory, "enabled");
        logPath = Path.Combine(directory, $"responses-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmssfff}-{Environment.ProcessId}.jsonl");
    }

    /// <summary>True when the opt-in marker exists and AI responses are being captured to disk.</summary>
    public Task<bool> IsCaptureEnabledAsync(CancellationToken cancellationToken) =>
        Task.Run(() => File.Exists(optInPath), cancellationToken);

    /// <summary>Deletes trace files older than the retention age and keeps only the newest files beyond the count cap.</summary>
    public Task SweepAsync(CancellationToken cancellationToken, DateTimeOffset? now = null) => Task.Run(() =>
    {
        try
        {
            if (!Directory.Exists(directory)) return;
            var cutoff = (now ?? DateTimeOffset.UtcNow) - RetentionAge;
            var files = new DirectoryInfo(directory).EnumerateFiles("responses-*.jsonl")
                .Where(f => !string.Equals(f.FullName, logPath, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .ToList();
            for (var index = 0; index < files.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (index >= RetentionMaxFiles - 1 || files[index].LastWriteTimeUtc < cutoff.UtcDateTime)
                    files[index].Delete();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Retention is best effort; a locked file is retried on the next start.
        }
    }, cancellationToken);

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
