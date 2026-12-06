using System.Text.Json;
using Reviteer.Standards.Features.PdfImporter;

namespace Reviteer.Desktop.Features.AiProviders;

public sealed record ManagedAiGatewayOptions(
    string? ProxyBaseUrl = null,
    bool ManagedInferenceEnabled = false);

public sealed record ManagedBudgetSummary(int? EstimatedMicroUsd, int? RemainingJobs, string? Reason);

public sealed record ManagedSessionCredential(
    string SessionToken,
    string HardwareFingerprintHash,
    string? Email = null,
    string? DisplayName = null);

public interface IManagedSessionCredentialProvider
{
    Task<ManagedSessionCredential?> GetSessionCredentialAsync(CancellationToken cancellationToken);
}

/// <summary>Reads and persists a pilot session provisioned by Reviteer auth, encrypted to the current Windows user.</summary>
public sealed class DefaultManagedSessionCredentialProvider(string? sessionPath = null) : IManagedSessionCredentialProvider
{
    private sealed record StoredSession(
        string SessionToken,
        string HardwareFingerprintHash,
        DateTimeOffset ExpiresAtUtc,
        string? Email = null,
        string? DisplayName = null);
    private static readonly JsonSerializerOptions SessionJson = new(JsonSerializerDefaults.Web);

    public string ResolveSessionPath()
    {
        if (!string.IsNullOrWhiteSpace(sessionPath))
            return sessionPath;
        var envPath = Environment.GetEnvironmentVariable("REVITEER_MANAGED_AI_SESSION_FILE");
        if (!string.IsNullOrWhiteSpace(envPath))
            return envPath;
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Reviteer",
            "managed-session.bin");
    }

    public async Task<ManagedSessionCredential?> GetSessionCredentialAsync(CancellationToken cancellationToken)
    {
        var path = ResolveSessionPath();
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            return null;
        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, true);
            if (stream.Length is <= 0 or > 16384) return null;
            var bytes = new byte[stream.Length];
            await stream.ReadExactlyAsync(bytes, cancellationToken).ConfigureAwait(false);
            var session = JsonSerializer.Deserialize<StoredSession>(OcrSessionTokenProtection.Unprotect(bytes), SessionJson);
            if (session is null || session.ExpiresAtUtc <= DateTimeOffset.UtcNow ||
                string.IsNullOrWhiteSpace(session.SessionToken) || session.SessionToken.Any(char.IsWhiteSpace) ||
                session.HardwareFingerprintHash is not { Length: 64 } ||
                session.HardwareFingerprintHash.Any(value => !char.IsAsciiHexDigitLower(value)))
                return null;
            return new(session.SessionToken, session.HardwareFingerprintHash, session.Email, session.DisplayName);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException
            or System.Security.Cryptography.CryptographicException)
        {
            return null;
        }
    }

    public async Task SaveSessionAsync(
        string sessionToken,
        string hardwareFingerprintHash,
        DateTimeOffset expiresAtUtc,
        CancellationToken cancellationToken,
        string? email = null,
        string? displayName = null)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("DPAPI session storage requires Windows.");

        var path = ResolveSessionPath();
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
            Directory.CreateDirectory(directory);

        var payload = JsonSerializer.Serialize(
            new StoredSession(sessionToken, hardwareFingerprintHash, expiresAtUtc, email, displayName),
            SessionJson);
        var protectedBytes = OcrSessionTokenProtection.Protect(payload);

        // Write-then-replace so a crash mid-save leaves the previous session file intact.
        var temporaryPath = Path.Combine(directory ?? Path.GetTempPath(), $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var stream = new FileStream(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                4096,
                FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await stream.WriteAsync(protectedBytes, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                try
                {
                    File.Delete(temporaryPath);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    // Best-effort cleanup of an abandoned temp file.
                }
            }
        }
    }

    public void ClearSession()
    {
        var path = ResolveSessionPath();
        if (File.Exists(path))
            File.Delete(path);
    }
}
