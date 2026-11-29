using System.Text;

namespace Reviteer.Standards.Features.PdfOcrBenchmark;

/// <summary>Character error rate by script, using a supplied ground-truth transcription.</summary>
public static class TextAccuracy
{
    public static double? English(string expected, string actual) => Score(expected, actual, IsEnglish);

    public static double? Arabic(string expected, string actual) => Score(expected, actual, IsArabic);

    private static double? Score(string expected, string actual, Func<char, bool> include)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(actual);
        var reference = new string(expected.Normalize(NormalizationForm.FormC).Where(include).ToArray()).ToUpperInvariant();
        var observed = new string(actual.Normalize(NormalizationForm.FormC).Where(include).ToArray()).ToUpperInvariant();
        if (reference.Length == 0)
        {
            return null;
        }

        var previous = Enumerable.Range(0, observed.Length + 1).ToArray();
        var current = new int[observed.Length + 1];
        for (var i = 1; i <= reference.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= observed.Length; j++)
            {
                current[j] = Math.Min(Math.Min(previous[j] + 1, current[j - 1] + 1),
                    previous[j - 1] + (reference[i - 1] == observed[j - 1] ? 0 : 1));
            }

            (previous, current) = (current, previous);
        }

        return Math.Max(0, 1d - (double)previous[observed.Length] / reference.Length);
    }

    private static bool IsEnglish(char value) => value is >= 'A' and <= 'Z' or >= 'a' and <= 'z';

    private static bool IsArabic(char value) => value is >= '\u0600' and <= '\u06ff' && char.IsLetter(value);
}
