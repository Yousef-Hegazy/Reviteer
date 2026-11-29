using System.Globalization;
using System.Text.RegularExpressions;

namespace Reviteer.Enrichment.Features.HeightCascade;

// Callers select the relevant annotation or schedule cell; this parser does not
// infer an association between unrelated CAD entities. Dimensions use centimetres,
// while signed elevation datums use metres and all returned values use millimetres.
public static partial class HeightAnnotationParser
{
    public static double? ParseOpeningHeightMm(string text) => ParsePositive(Dimension().Match(text ?? string.Empty), 2, 10);
    public static double? ParseSillHeightMm(string text) => ParsePositive(Sill().Match(text ?? string.Empty), 1, 10);

    public static double? ParseDatumElevationMm(string text)
    {
        var match = Datum().Match(text ?? string.Empty);
        return match.Success && double.TryParse(match.Groups[1].Value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out var metres) && double.IsFinite(metres * 1000) ? metres * 1000 : null;
    }

    private static double? ParsePositive(Match match, int group, double scale) =>
        match.Success && double.TryParse(match.Groups[group].Value, NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out var value) && value > 0 && double.IsFinite(value * scale) ? value * scale : null;

    [GeneratedRegex(@"^\s*(\d+(?:\.\d+)?)\s*[xX×]\s*(\d+(?:\.\d+)?)\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex Dimension();
    [GeneratedRegex(@"^\s*SH\s*:\s*(\d+(?:\.\d+)?)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Sill();
    [GeneratedRegex(@"^\s*([+-]\d+(?:\.\d+)?)\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex Datum();
}
