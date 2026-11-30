using System.Security;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Reviteer.Desktop.Features.DesktopSettings;

/// <summary>Per-user desktop preferences stored locally on-device.</summary>
public sealed record DesktopSettings(string? LastCadDirectory = null);

/// <summary>Provides persisted per-user desktop settings without granting file access permissions.</summary>
public interface IDesktopSettingsStore
{
    Task<string?> GetInitialCadDirectoryAsync(CancellationToken cancellationToken = default);
    Task SaveLastCadDirectoryAsync(string directoryPath, CancellationToken cancellationToken = default);
}

/// <summary>Atomically reads and writes per-user desktop settings in LocalApplicationData.</summary>
public sealed partial class DesktopSettingsStore : IDesktopSettingsStore, IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private readonly string settingsFilePath;
    private readonly ILogger<DesktopSettingsStore>? logger;
    private readonly SemaphoreSlim mutex = new(1, 1);

    public DesktopSettingsStore(string? settingsFilePath = null, ILogger<DesktopSettingsStore>? logger = null)
    {
        this.settingsFilePath = string.IsNullOrWhiteSpace(settingsFilePath)
            ? GetDefaultSettingsFilePath()
            : Path.GetFullPath(settingsFilePath);
        this.logger = logger;
    }

    public static string GetDefaultSettingsFilePath() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Reviteer",
            "desktop-settings.json");

    public async Task<string?> GetInitialCadDirectoryAsync(CancellationToken cancellationToken = default)
    {
        DesktopSettings settings;
        await mutex.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            settings = await ReadSettingsUnsafeAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            mutex.Release();
        }

        return await Task.Run(() => TryNormalizeExistingDirectory(settings.LastCadDirectory), cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task SaveLastCadDirectoryAsync(string directoryPath, CancellationToken cancellationToken = default)
    {
        var normalized = await Task.Run(() => TryNormalizeExistingDirectory(directoryPath), cancellationToken)
            .ConfigureAwait(false);
        if (normalized is null)
        {
            return;
        }

        await mutex.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var current = await ReadSettingsUnsafeAsync(cancellationToken).ConfigureAwait(false);
            if (string.Equals(current.LastCadDirectory, normalized, StringComparison.OrdinalIgnoreCase)
                && File.Exists(settingsFilePath))
            {
                return;
            }

            var updated = current with { LastCadDirectory = normalized };
            await WriteSettingsAtomicallyUnsafeAsync(updated, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            mutex.Release();
        }
    }

    public void Dispose() => mutex.Dispose();

    private async Task<DesktopSettings> ReadSettingsUnsafeAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(settingsFilePath))
        {
            return new DesktopSettings();
        }

        try
        {
            await using var stream = new FileStream(
                settingsFilePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                4096,
                FileOptions.Asynchronous);
            return await JsonSerializer.DeserializeAsync<DesktopSettings>(stream, JsonOptions, cancellationToken)
                .ConfigureAwait(false) ?? new DesktopSettings();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            if (logger is not null)
            {
                LogSettingsReadFallback(logger, ex, settingsFilePath);
            }

            return new DesktopSettings();
        }
    }

    private async Task WriteSettingsAtomicallyUnsafeAsync(DesktopSettings settings, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(settingsFilePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var tempPath = Path.Combine(
            directory ?? Path.GetTempPath(),
            $".{Path.GetFileName(settingsFilePath)}.{Guid.NewGuid():N}.tmp");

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
                await JsonSerializer.SerializeAsync(stream, settings, JsonOptions, cancellationToken)
                    .ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            File.Move(tempPath, settingsFilePath, overwrite: true);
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
                    // Best-effort cleanup of abandoned temp file.
                }
            }
        }
    }

    private static string? TryNormalizeExistingDirectory(string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath) || !Path.IsPathFullyQualified(rawPath))
        {
            return null;
        }

        if (rawPath.IndexOf(':', 2) >= 0
            || rawPath.Split(['\\', '/']).Skip(1).Any(part => part == ".."))
        {
            return null;
        }

        try
        {
            var full = Path.GetFullPath(rawPath);
            var root = Path.GetPathRoot(full);
            if (!string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
            {
                full = Path.TrimEndingDirectorySeparator(full);
            }

            return Directory.Exists(full) ? full : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or SecurityException)
        {
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to read desktop settings at '{SettingsPath}'; falling back to defaults.")]
    private static partial void LogSettingsReadFallback(ILogger logger, Exception ex, string settingsPath);
}
