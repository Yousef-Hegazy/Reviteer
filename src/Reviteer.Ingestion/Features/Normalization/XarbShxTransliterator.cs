using System.Text;

namespace Reviteer.Ingestion.Features.Normalization;

public static class XarbShxTransliterator
{
    private static readonly HashSet<string> SupportedFonts = new(StringComparer.OrdinalIgnoreCase)
    {
        "xarb", "xarb.shx", "xarab", "xarab.shx"
    };

    private static readonly Dictionary<char, string> CharMap = new()
    {
        ['q'] = "ض",
        ['Q'] = "ض",
        ['w'] = "ص",
        ['W'] = "ص",
        ['e'] = "ث",
        ['E'] = "ث",
        ['r'] = "ق",
        ['R'] = "ق",
        ['t'] = "ف",
        ['T'] = "ف",
        ['\u0153'] = "ف",
        ['y'] = "غ",
        ['Y'] = "غ",
        ['u'] = "ع",
        ['U'] = "ع",
        ['\u2013'] = "ع",
        ['i'] = "ه",
        ['I'] = "ه",
        ['o'] = "خ",
        ['O'] = "خ",
        ['\u00b2'] = "خ",
        ['p'] = "ح",
        ['P'] = "ح",
        ['['] = "ج",
        ['{'] = "ج",
        [']'] = "د",
        ['}'] = "د",
        ['a'] = "ش",
        ['A'] = "ش",
        ['s'] = "س",
        ['S'] = "س",
        ['d'] = "ي",
        ['D'] = "ي",
        ['\u00e5'] = "ي",
        ['f'] = "ب",
        ['F'] = "ب",
        ['g'] = "ل",
        ['G'] = "ل",
        ['h'] = "ا",
        ['H'] = "ا",
        ['j'] = "ت",
        ['J'] = "ت",
        ['k'] = "ن",
        ['K'] = "ن",
        ['l'] = "م",
        ['L'] = "م",
        [';'] = "ك",
        [':'] = "ك",
        ['\''] = "ط",
        ['"'] = "ط",
        ['z'] = "ئ",
        ['Z'] = "ئ",
        ['x'] = "ء",
        ['X'] = "ء",
        ['c'] = "ؤ",
        ['C'] = "ؤ",
        ['v'] = "ر",
        ['V'] = "ر",
        ['b'] = "لا",
        ['B'] = "لأ",
        ['n'] = "ى",
        ['N'] = "ى",
        ['m'] = "ة",
        ['M'] = "ة",
        [','] = "و",
        ['<'] = "و",
        ['.'] = "ز",
        ['>'] = "ز",
        ['/'] = "ظ",
        ['?'] = "؟",
        ['`'] = "ذ",
        ['~'] = "ذ"
    };

    private static readonly HashSet<char> NumericContextPunctuation = ['.', ',', '/', ':'];

    public static bool IsSupportedFont(string? fontName, string? bigFontName) =>
        (!string.IsNullOrWhiteSpace(fontName) && SupportedFonts.Contains(fontName.Trim()))
        || (!string.IsNullOrWhiteSpace(bigFontName) && SupportedFonts.Contains(bigFontName.Trim()));

    public static bool TryDecode(string text, string? fontName, string? bigFontName, out string decoded)
    {
        decoded = text;
        if (string.IsNullOrEmpty(text) || !IsSupportedFont(fontName, bigFontName))
        {
            return false;
        }

        if (ContainsUnicodeArabic(text) || !ContainsTransliteratableGlyphs(text))
        {
            return false;
        }

        var builder = new StringBuilder(text.Length * 2);
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (ch == '_')
            {
                continue;
            }

            if (NumericContextPunctuation.Contains(ch) && IsInsideNumericToken(text, i))
            {
                builder.Append(ch);
                continue;
            }

            if (CharMap.TryGetValue(ch, out var mapped))
            {
                builder.Append(mapped);
            }
            else
            {
                builder.Append(ch);
            }
        }

        var result = CollapseInnerSpaces(builder.ToString());
        if (string.IsNullOrWhiteSpace(result))
        {
            return false;
        }

        decoded = result;
        return true;
    }

    private static bool ContainsUnicodeArabic(string text)
    {
        foreach (var ch in text)
        {
            if (ch is >= '\u0600' and <= '\u06ff'
                or >= '\u0750' and <= '\u077f'
                or >= '\u08a0' and <= '\u08ff'
                or >= '\ufb50' and <= '\ufdff'
                or >= '\ufe70' and <= '\ufeff')
            {
                return true;
            }
        }

        return false;
    }

    private static bool ContainsTransliteratableGlyphs(string text)
    {
        foreach (var ch in text)
        {
            if (CharMap.ContainsKey(ch) && !NumericContextPunctuation.Contains(ch))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsInsideNumericToken(string text, int index)
    {
        var prevIsDigit = index > 0 && char.IsDigit(text[index - 1]);
        var nextIsDigit = index + 1 < text.Length && char.IsDigit(text[index + 1]);
        return prevIsDigit && nextIsDigit;
    }

    private static string CollapseInnerSpaces(string input)
    {
        var lines = input.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var parts = lines[i].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            lines[i] = string.Join(' ', parts);
        }

        return string.Join('\n', lines).Trim();
    }
}
