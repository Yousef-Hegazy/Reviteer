using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Reviteer.Ingestion.Features.Normalization;

public sealed record ProcessedCadText(
    string OriginalText,
    string NormalizedText,
    string? DiagnosticCode,
    string? DiagnosticDetail);

public static partial class CadTextProcessor
{
    private static readonly HashSet<string> KnownShxFontsWithoutExtension = new(StringComparer.OrdinalIgnoreCase)
    {
        "txt", "romans", "romanc", "romand", "romant", "simplex", "duplex", "complex",
        "isocp", "isocp2", "isocp3", "italic", "italicc", "italict",
        "xarb", "xarab", "ashraf", "sosa", "ltypeshp", "monotxt", "gothice", "gothicg", "gothici"
    };

    private static readonly HashSet<string> LegacyArabicShxFonts = new(StringComparer.OrdinalIgnoreCase)
    {
        "xarb.shx", "xarab.shx", "xarb", "xarab", "ashraf.shx", "ashraf", "sosa.shx", "sosa",
        "x-arab1b.shx", "y-arab1b.shx"
    };

    [GeneratedRegex(@"\\U\+([0-9A-Fa-f]{4})", RegexOptions.CultureInvariant)]
    private static partial Regex UnicodeEscapeRegex();

    [GeneratedRegex(@"\\([fFhHwWqQtTaAcCpP])([^;]*);", RegexOptions.CultureInvariant)]
    private static partial Regex InlineControlWithSemicolonRegex();

    [GeneratedRegex(@"\\S([^;\^/\#]*)[\^/\#]([^;]*);", RegexOptions.CultureInvariant)]
    private static partial Regex StackedFractionRegex();

    [GeneratedRegex(@"\\[LlOoKk]", RegexOptions.CultureInvariant)]
    private static partial Regex ToggleFormatRegex();

    [GeneratedRegex(@"\\[A-Za-z][^;\s]*", RegexOptions.CultureInvariant)]
    private static partial Regex UnknownControlRegex();

    public static ProcessedCadText Process(
        string? rawText,
        string sourceKind,
        string? fontName,
        string? bigFontName,
        bool visualArabic,
        bool normalizeArabic)
    {
        var original = rawText ?? string.Empty;
        var hasUnsupportedFormatting = false;
        var formattingReasons = new List<string>();

        var working = original;
        if (string.Equals(sourceKind, "MTEXT", StringComparison.OrdinalIgnoreCase))
        {
            working = NormalizeMText(working, out hasUnsupportedFormatting, formattingReasons);
        }
        else
        {
            working = ReplaceCommonTextEscapes(working);
        }

        var decodedLegacyShx = false;
        if (normalizeArabic && !string.IsNullOrEmpty(working))
        {
            decodedLegacyShx = XarbShxTransliterator.TryDecode(working, fontName, bigFontName, out var decodedShx);
            if (decodedLegacyShx)
            {
                working = decodedShx;
            }

            working = ArabicTextNormalizer.Normalize(working, visualArabic && !decodedLegacyShx);
        }

        var hasUnsupportedFont = IsUnsupportedFont(fontName, bigFontName, original, decodedLegacyShx, out var fontReason);
        string? diagnosticCode = (hasUnsupportedFont, hasUnsupportedFormatting) switch
        {
            (true, true) => "UNSUPPORTED_FONT_AND_FORMATTING",
            (true, false) => "UNSUPPORTED_FONT",
            (false, true) => "UNSUPPORTED_FORMATTING",
            _ => null
        };

        var details = new List<string>();
        if (fontReason is not null) details.Add(fontReason);
        if (formattingReasons.Count > 0) details.AddRange(formattingReasons);
        var diagnosticDetail = details.Count > 0 ? string.Join(" ", details) : null;

        return new ProcessedCadText(original, working, diagnosticCode, diagnosticDetail);
    }

    private static string ReplaceCommonTextEscapes(string text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var replaced = text
            .Replace("%%d", "°", StringComparison.OrdinalIgnoreCase)
            .Replace("%%p", "±", StringComparison.OrdinalIgnoreCase)
            .Replace("%%c", "∅", StringComparison.OrdinalIgnoreCase);

        return UnicodeEscapeRegex().Replace(replaced, m =>
            int.TryParse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code)
                ? char.ConvertFromUtf32(code)
                : m.Value);
    }

    private static string NormalizeMText(string text, out bool hasUnsupportedFormatting, List<string> reasons)
    {
        hasUnsupportedFormatting = false;
        if (string.IsNullOrEmpty(text)) return string.Empty;

        const string escapedBackslash = "\u0001BS\u0001";
        const string escapedOpenBrace = "\u0001OB\u0001";
        const string escapedCloseBrace = "\u0001CB\u0001";

        var s = text
            .Replace(@"\\", escapedBackslash, StringComparison.Ordinal)
            .Replace(@"\{", escapedOpenBrace, StringComparison.Ordinal)
            .Replace(@"\}", escapedCloseBrace, StringComparison.Ordinal)
            .Replace(@"\P", "\n", StringComparison.OrdinalIgnoreCase)
            .Replace(@"\~", " ", StringComparison.Ordinal);

        s = ReplaceCommonTextEscapes(s);

        if (StackedFractionRegex().IsMatch(s))
        {
            hasUnsupportedFormatting = true;
            reasons.Add("MTEXT stacked fraction formatting was flattened.");
            s = StackedFractionRegex().Replace(s, "$1/$2");
        }

        if (InlineControlWithSemicolonRegex().IsMatch(s))
        {
            hasUnsupportedFormatting = true;
            reasons.Add("MTEXT inline font/style formatting codes were stripped.");
            s = InlineControlWithSemicolonRegex().Replace(s, string.Empty);
        }

        if (ToggleFormatRegex().IsMatch(s))
        {
            hasUnsupportedFormatting = true;
            if (reasons.Count == 0) reasons.Add("MTEXT underline/overline formatting codes were stripped.");
            s = ToggleFormatRegex().Replace(s, string.Empty);
        }

        if (UnknownControlRegex().IsMatch(s))
        {
            hasUnsupportedFormatting = true;
            if (reasons.Count == 0) reasons.Add("Unsupported MTEXT control sequences were stripped.");
            s = UnknownControlRegex().Replace(s, string.Empty);
        }

        if (s.Contains('{') || s.Contains('}'))
        {
            s = s.Replace("{", string.Empty, StringComparison.Ordinal)
                 .Replace("}", string.Empty, StringComparison.Ordinal);
        }

        return s
            .Replace(escapedBackslash, @"\", StringComparison.Ordinal)
            .Replace(escapedOpenBrace, "{", StringComparison.Ordinal)
            .Replace(escapedCloseBrace, "}", StringComparison.Ordinal);
    }

    private static bool IsUnsupportedFont(string? fontName, string? bigFontName, string original, bool decodedLegacyShx, out string? reason)
    {
        reason = null;
        var hasBigFont = !string.IsNullOrWhiteSpace(bigFontName);
        var trimmedFont = fontName?.Trim();
        var isShx = !string.IsNullOrWhiteSpace(trimmedFont) &&
            (trimmedFont.EndsWith(".shx", StringComparison.OrdinalIgnoreCase) ||
             KnownShxFontsWithoutExtension.Contains(trimmedFont));

        if (!isShx && !hasBigFont)
        {
            return false;
        }

        var fontDisplay = hasBigFont && !string.IsNullOrWhiteSpace(trimmedFont)
            ? $"{trimmedFont} + {bigFontName!.Trim()}"
            : !string.IsNullOrWhiteSpace(trimmedFont)
                ? trimmedFont
                : bigFontName!.Trim();

        var isLegacyArabicShx = (!string.IsNullOrWhiteSpace(trimmedFont) && LegacyArabicShxFonts.Contains(trimmedFont)) ||
                                (!string.IsNullOrWhiteSpace(bigFontName) && LegacyArabicShxFonts.Contains(bigFontName.Trim()));

        var hasAscii = original.Any(c => c is >= '!' and <= '~');
        reason = isLegacyArabicShx && hasAscii
            ? decodedLegacyShx
                ? $"Unsupported legacy Arabic SHX font '{fontDisplay}'; decoded to Unicode Arabic with original glyph codes preserved."
                : $"Unsupported legacy Arabic SHX font '{fontDisplay}'; original glyph codes preserved."
            : $"Unsupported CAD SHX font '{fontDisplay}'.";
        return true;
    }
}
