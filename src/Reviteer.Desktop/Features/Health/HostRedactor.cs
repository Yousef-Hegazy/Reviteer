using System.Text.RegularExpressions;

namespace Reviteer.Desktop.Features.Health;

/// <summary>Removes paths, URLs, user names and credential-looking tokens from text that is logged or shown on screen.</summary>
public static partial class HostRedactor
{
    [GeneratedRegex(@"https?://[^\s'""<>]+", RegexOptions.IgnoreCase)]
    private static partial Regex UrlPattern();

    [GeneratedRegex(@"(?:[A-Za-z]:[\\/]|\\\\)[^\s'""<>|?*]+")]
    private static partial Regex WindowsPathPattern();

    [GeneratedRegex(@"(?i)\b(bearer\s+|api[_-]?key[=:]\s*|token[=:]\s*|sk-)[A-Za-z0-9._\-]{8,}")]
    private static partial Regex SecretPattern();

    public static string Redact(string? text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var result = SecretPattern().Replace(text, "[secret]");
        result = UrlPattern().Replace(result, "[url]");
        result = WindowsPathPattern().Replace(result, "[path]");
        var user = Environment.UserName;
        if (!string.IsNullOrEmpty(user) && user.Length > 2)
            result = result.Replace(user, "[user]", StringComparison.OrdinalIgnoreCase);
        return result.Length > 4000 ? result[..4000] : result;
    }
}
