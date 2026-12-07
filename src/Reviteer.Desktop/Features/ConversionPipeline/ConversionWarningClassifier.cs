using System.Text.RegularExpressions;
using Reviteer.Contracts;

namespace Reviteer.Desktop.Features.ConversionPipeline;

/// <summary>
/// Attaches stable machine codes to the host's English warning strings so the UI groups and localizes
/// by code instead of parsing prose (which breaks in Arabic).
/// </summary>
public static class ConversionWarningClassifier
{
    public const string UnmappedLayer = "unmapped_layer";
    public const string UnhostedOpening = "unhosted_opening";
    public const string AmbiguousHost = "ambiguous_host";
    public const string DroppedEntity = "dropped_entity";
    public const string CurvedSkipped = "curved_skipped";
    public const string Defaulted = "defaulted";
    public const string Other = "other";

    // Prefix, code, and whether the subject is the whole remainder (layer names may contain spaces) or its first token (an id).
    private static readonly (string Prefix, string Code, bool WholeRemainder)[] Prefixes =
    [
        ("Unmapped layer:", UnmappedLayer, true),
        ("Unhosted opening:", UnhostedOpening, false),
        ("Ambiguous host for opening ", AmbiguousHost, false),
        ("Dropped entity ", DroppedEntity, false),
        ("Curved polyline skipped:", CurvedSkipped, true),
    ];

    private static readonly Regex DefaultedPattern = new(@"\b(default(?:ed)?|assumption)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    public static ConversionWarning Classify(string? message)
    {
        var text = message ?? string.Empty;
        foreach (var (prefix, code, whole) in Prefixes)
        {
            if (!text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            var subject = text[prefix.Length..].Trim();
            if (!whole)
            {
                var cut = subject.IndexOfAny([' ', ':']);
                if (cut > 0) subject = subject[..cut];
            }

            return new ConversionWarning(code, text, string.IsNullOrWhiteSpace(subject) ? null : subject);
        }

        return new ConversionWarning(DefaultedPattern.IsMatch(text) ? Defaulted : Other, text);
    }

    public static IReadOnlyList<ConversionWarning> ClassifyAll(IEnumerable<string>? messages) =>
        messages is null ? [] : messages.Select(Classify).ToArray();
}
