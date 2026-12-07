using System.Text.RegularExpressions;

namespace Reviteer.Standards.Features.ProfileLoader;

/// <summary>
/// A profile layer entry that is more than an exact name: a wildcard (<c>*</c>, <c>?</c>) or an explicit
/// <c>re:</c> regular expression. Matching is case-insensitive, anchored and bounded by a short timeout.
/// </summary>
public sealed class LayerNamePattern
{
    public const string RegexPrefix = "re:";
    private readonly Regex _regex;

    private LayerNamePattern(string source, Regex regex, int specificity)
    {
        Source = source;
        _regex = regex;
        Specificity = specificity;
    }

    public string Source { get; }
    /// <summary>Number of literal characters; longer literals win over broad patterns.</summary>
    public int Specificity { get; }

    public static bool IsPattern(string? entry) =>
        entry is not null && (entry.StartsWith(RegexPrefix, StringComparison.OrdinalIgnoreCase) || entry.AsSpan().IndexOfAny('*', '?') >= 0);

    public static LayerNamePattern Create(string entry)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entry);
        const RegexOptions options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        var timeout = TimeSpan.FromMilliseconds(50);
        if (entry.StartsWith(RegexPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var body = entry[RegexPrefix.Length..];
            if (body.Length == 0 || body.Length > 200) throw new ArgumentException("Invalid layer regex length.", nameof(entry));
            return new(entry, new Regex("^(?:" + body + ")$", options, timeout), body.Count(char.IsLetterOrDigit));
        }
        var escaped = Regex.Escape(entry).Replace(@"\*", ".*").Replace(@"\?", ".");
        return new(entry, new Regex("^" + escaped + "$", options, timeout), entry.Count(c => c is not '*' and not '?'));
    }

    public bool IsMatch(string layer)
    {
        try { return _regex.IsMatch(layer); }
        catch (RegexMatchTimeoutException) { return false; }
    }
}
