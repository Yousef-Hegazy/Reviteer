using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Reviteer.Standards.Features.PdfImporter;

namespace Reviteer.Desktop.Features.AiProviders;

/// <summary>
/// GW-08: the hardware hash alone is client-asserted. The gateway issues a random device key once (POST /v1/ai/enroll);
/// it is kept encrypted with current-user DPAPI and signs <c>X-Reviteer-Device-Proof</c>. Without a key (gateway not
/// requiring proofs, or enrollment unavailable) requests simply omit the header.
/// </summary>
public sealed class ManagedDeviceKeyStore(string? keyPath = null)
{
    public const string ProofHeader = "X-Reviteer-Device-Proof";
    private sealed record StoredKey(string DeviceHash, string Account, string DeviceKey);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public static ManagedDeviceKeyStore Default { get; } = new();

    public string ResolvePath()
    {
        if (!string.IsNullOrWhiteSpace(keyPath)) return keyPath;
        var env = Environment.GetEnvironmentVariable("REVITEER_MANAGED_AI_DEVICE_KEY_FILE");
        if (!string.IsNullOrWhiteSpace(env)) return env;
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Reviteer", "managed-device-key.bin");
    }

    /// <summary>Returns the stored key only when it was issued for this device hash; otherwise null.</summary>
    public async Task<string?> GetKeyAsync(string deviceHash, CancellationToken cancellationToken)
    {
        var stored = await ReadAsync(cancellationToken).ConfigureAwait(false);
        return stored is not null && stored.DeviceHash == deviceHash ? stored.DeviceKey : null;
    }

    public async Task<bool> HasKeyForAsync(string deviceHash, string account, CancellationToken cancellationToken)
    {
        var stored = await ReadAsync(cancellationToken).ConfigureAwait(false);
        return stored is not null && stored.DeviceHash == deviceHash
            && string.Equals(stored.Account, account, StringComparison.OrdinalIgnoreCase);
    }

    public async Task SaveAsync(string deviceHash, string account, string deviceKey, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("DPAPI storage requires Windows.");
        await WriteLockedAsync(() => WriteAsync(new StoredKey(deviceHash, account, deviceKey), cancellationToken), cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Drops a key that belongs to another account (it can never match this account's entitlement).</summary>
    public Task ClearAsync(CancellationToken cancellationToken) =>
        WriteLockedAsync(() =>
        {
            var path = ResolvePath();
            if (File.Exists(path)) File.Delete(path);
            return Task.CompletedTask;
        }, cancellationToken);

    /// <summary>Adds the proof header when a key exists. Never throws on a missing or unreadable key.</summary>
    public async Task ApplyProofAsync(HttpRequestMessage request, string deviceHash, string operation, CancellationToken cancellationToken)
    {
        var key = await GetKeyAsync(deviceHash, cancellationToken).ConfigureAwait(false);
        if (key is null) return;
        request.Headers.Remove(ProofHeader);
        request.Headers.TryAddWithoutValidation(ProofHeader, SignProof(key, deviceHash, operation, DateTimeOffset.UtcNow));
    }

    public static string SignProof(string deviceKey, string deviceHash, string operation, DateTimeOffset now)
    {
        var timestamp = now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(deviceKey), Encoding.UTF8.GetBytes($"{timestamp}.{deviceHash}.{operation}"));
        return $"{timestamp}.{Convert.ToHexStringLower(mac)}";
    }

    /// <summary>Enrolls once per account on this device. Returns a user-facing reason only when the device is locked out.</summary>
    public async Task<string?> EnrollAsync(
        HttpClient http, Uri gatewayBase, string sessionToken, string deviceHash, string account, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows()) return null;
        if (await HasKeyForAsync(deviceHash, account, cancellationToken).ConfigureAwait(false)) return null;
        if (await GetKeyAsync(deviceHash, cancellationToken).ConfigureAwait(false) is not null)
            await ClearAsync(cancellationToken).ConfigureAwait(false);

        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(gatewayBase, "/v1/ai/enroll"))
        {
            Content = JsonContent.Create(new { })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", sessionToken);
        request.Headers.TryAddWithoutValidation("X-Reviteer-Device-Hash", deviceHash);
        try
        {
            using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
                if (doc.RootElement.TryGetProperty("deviceKey", out var key) && key.ValueKind == JsonValueKind.String
                    && key.GetString() is { Length: > 0 } deviceKey)
                    await SaveAsync(deviceHash, account, deviceKey, cancellationToken).ConfigureAwait(false);
                return null;
            }

            // 409 device_already_enrolled and no local key: the key was lost (reinstall, profile reset). The gateway issues
            // it once, so an administrator must reset it. 403/404 (not entitled yet, older gateway) retry on next sign-in.
            return (int)response.StatusCode == 409
                ? "This PC was enrolled before but its device key is missing. Ask an admin to reset your device enrollment."
                : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or IOException)
        {
            return null;
        }
    }

    private async Task<StoredKey?> ReadAsync(CancellationToken cancellationToken)
    {
        var path = ResolvePath();
        if (!OperatingSystem.IsWindows() || !Path.IsPathFullyQualified(path)) return null;
        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 4096, true);
            if (stream.Length is <= 0 or > 4096) return null;
            var bytes = new byte[stream.Length];
            await stream.ReadExactlyAsync(bytes, cancellationToken).ConfigureAwait(false);
            var stored = JsonSerializer.Deserialize<StoredKey>(OcrSessionTokenProtection.Unprotect(bytes), Json);
            return stored is { DeviceKey.Length: > 0, DeviceHash.Length: 64 } ? stored : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or CryptographicException)
        {
            return null;
        }
    }

    [SupportedOSPlatform("windows")]
    private async Task WriteAsync(StoredKey stored, CancellationToken cancellationToken)
    {
        var path = ResolvePath();
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
        var protectedBytes = OcrSessionTokenProtection.Protect(JsonSerializer.Serialize(stored, Json));
        var temporary = Path.Combine(directory ?? Path.GetTempPath(), $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            await File.WriteAllBytesAsync(temporary, protectedBytes, cancellationToken).ConfigureAwait(false);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private static async Task WriteLockedAsync(Func<Task> action, CancellationToken cancellationToken)
    {
        await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { await action().ConfigureAwait(false); }
        finally { Gate.Release(); }
    }
}
