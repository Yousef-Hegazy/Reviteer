using System.Globalization;
using System.Text;

namespace Reviteer.Ingestion.Features.Normalization;

public static class ArabicTextNormalizer
{
    public static string Decode(ReadOnlySpan<byte> bytes, bool windows1256, bool visualOrder = false)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var encoding = windows1256
            ? Encoding.GetEncoding(1256, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)
            : new UTF8Encoding(false, true);
        return Normalize(encoding.GetString(bytes), visualOrder);
    }

    public static string Normalize(string text, bool visualOrder = false)
    {
        ArgumentNullException.ThrowIfNull(text);
        var normalized = text.Normalize(NormalizationForm.FormKC);
        if (!visualOrder) return normalized;
        var elements = StringInfo.GetTextElementEnumerator(normalized);
        var result = new StringBuilder();
        var run = new List<string>();
        while (elements.MoveNext())
        {
            var element = elements.GetTextElement();
            if (IsArabic(element)) run.Add(element);
            else
            {
                Flush(run, result);
                result.Append(element);
            }
        }
        Flush(run, result);
        return result.ToString();
    }

    private static bool IsArabic(string element)
    {
        var c = element[0];
        return c is >= '\u0600' and <= '\u06ff' or >= '\u0750' and <= '\u077f' or >= '\u08a0' and <= '\u08ff';
    }

    private static void Flush(List<string> run, StringBuilder result)
    {
        for (var i = run.Count - 1; i >= 0; i--) result.Append(run[i]);
        run.Clear();
    }
}
