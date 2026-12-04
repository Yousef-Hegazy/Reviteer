using System.Text.Json;
using Microsoft.Extensions.Logging;
using Reviteer.Contracts;

namespace Reviteer.Desktop.Features.AiProviders;

internal sealed record StoredProfileRecord(
    string ProfileId,
    string Name,
    AiProviderKind ProviderKind,
    string ModelId,
    string EndpointBaseUrl,
    string MaskedApiKey,
    string ProtectedApiKeyBase64,
    int KeyVersion,
    string CreatedAtUtc,
    string UpdatedAtUtc,
    string? RotatedAtUtc = null,
    string? LastTestedAtUtc = null,
    bool? LastTestSucceeded = null,
    bool? VerifiedToolCalling = null,
    AiProviderErrorCode? LastTestErrorCode = null);

internal sealed record StoredProfilesDocument(List<StoredProfileRecord> Profiles);

internal sealed partial class ProviderProfileFilePersistence(string storeFilePath, ILogger? logger)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    public async Task<StoredProfilesDocument> ReadDocumentUnsafeAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(storeFilePath))
        {
            return new StoredProfilesDocument([]);
        }

        try
        {
            await using var stream = new FileStream(
                storeFilePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                4096,
                FileOptions.Asynchronous);
            var doc = await JsonSerializer.DeserializeAsync<StoredProfilesDocument>(stream, JsonOptions, cancellationToken)
                .ConfigureAwait(false);
            return doc?.Profiles is not null ? doc : new StoredProfilesDocument([]);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            if (logger is not null)
            {
                LogProfileStoreReadFallback(logger, ex, storeFilePath);
            }

            return new StoredProfilesDocument([]);
        }
    }

    public async Task WriteDocumentAtomicallyUnsafeAsync(StoredProfilesDocument doc, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(storeFilePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var tempPath = Path.Combine(
            directory ?? Path.GetTempPath(),
            $".{Path.GetFileName(storeFilePath)}.{Guid.NewGuid():N}.tmp");

        try
        {
            await using (var stream = new FileStream(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                4096,
                FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(stream, doc, JsonOptions, cancellationToken)
                    .ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            File.Move(tempPath, storeFilePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch (IOException)
                {
                    // Best-effort cleanup.
                }
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to read AI provider profiles at '{StorePath}'; using empty profile list.")]
    private static partial void LogProfileStoreReadFallback(ILogger logger, Exception ex, string storePath);
}
