using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Reviteer.Desktop.Features.AiProviders;

/// <summary>
/// Protects user-owned provider API keys using current-user Windows DPAPI and masks/redacts secrets
/// before anything crosses into renderer IPC, MCP payloads, logs, reports, or telemetry.
/// </summary>
[SupportedOSPlatform("windows")]
public static partial class AiCredentialProtector
{
    private static readonly byte[] Entropy = "Reviteer.AiProviderProfile.v1"u8.ToArray();

    public static string ProtectToBase64(string rawApiKey)
    {
        var trimmed = ValidateRawApiKey(rawApiKey);
        var plainBytes = Encoding.UTF8.GetBytes(trimmed);
        try
        {
            var protectedBytes = ProtectedData.Protect(plainBytes, Entropy, DataProtectionScope.CurrentUser);
            return Convert.ToBase64String(protectedBytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plainBytes);
        }
    }

    public static string UnprotectFromBase64(string protectedBase64)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(protectedBase64);
        byte[] protectedBytes;
        try
        {
            protectedBytes = Convert.FromBase64String(protectedBase64);
        }
        catch (FormatException ex)
        {
            throw new CryptographicException("Stored provider credential is corrupted.", ex);
        }

        var plainBytes = ProtectedData.Unprotect(protectedBytes, Entropy, DataProtectionScope.CurrentUser);
        try
        {
            return Encoding.UTF8.GetString(plainBytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plainBytes);
        }
    }

    public static string ValidateRawApiKey(string? rawApiKey)
    {
        var trimmed = rawApiKey?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmed) || trimmed.Length < 8)
        {
            throw new AiProviderValidationException(
                Contracts.AiProviderErrorCode.ValidationError,
                "A valid API key (at least 8 characters) is required.");
        }

        if (trimmed.Any(char.IsControl) || trimmed.Any(char.IsWhiteSpace))
        {
            throw new AiProviderValidationException(
                Contracts.AiProviderErrorCode.ValidationError,
                "API key cannot contain whitespace or control characters.");
        }

        return trimmed;
    }

    public static string MaskApiKey(string rawApiKey)
    {
        var trimmed = rawApiKey?.Trim() ?? string.Empty;
        if (trimmed.Length <= 4)
        {
            return "••••";
        }

        return $"••••{trimmed[^4..]}";
    }

    public static string Redact(string? message, params string?[] knownSecrets)
    {
        if (string.IsNullOrEmpty(message))
        {
            return string.Empty;
        }

        var scrubbed = message;
        foreach (var secret in knownSecrets)
        {
            if (!string.IsNullOrWhiteSpace(secret))
            {
                scrubbed = scrubbed.Replace(secret, "[REDACTED]", StringComparison.Ordinal);
            }
        }

        scrubbed = BearerPattern().Replace(scrubbed, "Bearer [REDACTED]");
        scrubbed = SkPattern().Replace(scrubbed, "[REDACTED_KEY]");
        scrubbed = ApiKeyAssignmentPattern().Replace(scrubbed, "api_key=[REDACTED]");
        return scrubbed;
    }

    [GeneratedRegex(@"Bearer\s+[A-Za-z0-9._~+/=-]{6,}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BearerPattern();

    [GeneratedRegex(@"sk-[A-Za-z0-9_-]{12,}", RegexOptions.CultureInvariant)]
    private static partial Regex SkPattern();

    [GeneratedRegex(@"(?i)(api[_-]?key|x-api-key)\s*[:=]\s*[^\s,;""']+", RegexOptions.CultureInvariant)]
    private static partial Regex ApiKeyAssignmentPattern();
}
