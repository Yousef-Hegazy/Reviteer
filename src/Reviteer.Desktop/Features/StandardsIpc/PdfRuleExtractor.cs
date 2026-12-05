using System.Text.RegularExpressions;
using Reviteer.Standards.Features.PdfImporter;

namespace Reviteer.Desktop.Features.StandardsIpc;

public static partial class PdfRuleExtractor
{
    private static readonly (Regex Pattern, string TargetField, string Label)[] LayerMatchers =
    [
        (new Regex(@"\b(A-WALL-EXTR?|WALL-EXT[A-Z0-9_-]*)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), "wallsExterior", "Exterior Wall"),
        (new Regex(@"\b(A-WALL-INTR?|A-WALL-PART|WALL-INT[A-Z0-9_-]*)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), "wallsInterior", "Interior Wall"),
        (new Regex(@"\b(A-PARAPET[A-Z0-9_-]*|PARAPET[A-Z0-9_-]*)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), "parapets", "Stepped Parapet"),
        (new Regex(@"\b(A-DOOR[A-Z0-9_-]*)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), "doors", "Doors"),
        (new Regex(@"\b(A-WIND[A-Z0-9_-]*|A-GLAZ[A-Z0-9_-]*)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), "windows", "Windows"),
        (new Regex(@"\b(S-COLS?|S-STRC-COL[A-Z0-9_-]*)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), "columns", "Columns"),
        (new Regex(@"\b(S-SLAB[A-Z0-9_-]*|S-STRC-SLAB[A-Z0-9_-]*)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), "slabs", "Slabs"),
    ];

    private static readonly (Regex Pattern, string TargetField, string Label)[] DimensionMatchers =
    [
        (new Regex(@"(?:ground\s*floor|الدور\s*الأرضي)[^\d]{0,30}(\d{3,4})\s*(?:mm|مم)", RegexOptions.IgnoreCase | RegexOptions.Compiled), "floorToFloorGroundMm", "Ground Floor Height"),
        (new Regex(@"(?:typical\s*floor|الدور\s*المتكرر)[^\d]{0,30}(\d{3,4})\s*(?:mm|مم)", RegexOptions.IgnoreCase | RegexOptions.Compiled), "floorToFloorTypicalMm", "Typical Floor Height"),
        (new Regex(@"(?:parapet|السترة)[^\d]{0,30}(\d{3,4})\s*(?:mm|مم)", RegexOptions.IgnoreCase | RegexOptions.Compiled), "parapetHeightMm", "Parapet Height"),
        (new Regex(@"(?:door\s*head|عتب\s*الباب)[^\d]{0,30}(\d{3,4})\s*(?:mm|مم)", RegexOptions.IgnoreCase | RegexOptions.Compiled), "doorHeadHeightMm", "Door Head Height"),
        (new Regex(@"(?:wet\s*area\s*(?:slab\s*)?drop|هبوط\s*(?:البلاطة|دورات))[^\d]{0,30}(\d{2,4})\s*(?:mm|مم)", RegexOptions.IgnoreCase | RegexOptions.Compiled), "wetAreaSlabDropMm", "Wet Area Slab Drop"),
    ];

    private static string GetExcerpt(string text, Match match)
    {
        var lineStart = text.LastIndexOf('\n', match.Index);
        var lineEnd = text.IndexOf('\n', match.Index + match.Length);
        var start = Math.Max(lineStart + 1, match.Index - 65);
        var end = Math.Min(lineEnd < 0 ? text.Length : lineEnd, match.Index + match.Length + 65);
        return text[start..end].Trim();
    }

    public static IReadOnlyList<ExtractedPdfRuleDto> ExtractRules(PdfImportResult result)
    {
        var rules = new List<ExtractedPdfRuleDto>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var page in result.Pages)
        {
            var combinedText = string.Join(
                '\n',
                new[] { page.Text }.Concat(page.Rows.Select(r => string.Join(' ', r))));

            if (string.IsNullOrWhiteSpace(combinedText))
            {
                continue;
            }

            var confidencePercent = page.Source == PdfImportSource.Digital
                ? 98
                : (int)Math.Clamp(Math.Round((page.Confidence ?? 0.55) * 100), 10, 99);

            var confidenceLevel = confidencePercent >= 90
                ? "high"
                : confidencePercent >= 70
                    ? "review"
                    : "low";

            foreach (var (pattern, field, _) in LayerMatchers)
            {
                foreach (Match match in pattern.Matches(combinedText))
                {
                    var layerName = match.Groups[1].Value.ToUpperInvariant();
                    var dedupeKey = $"layer:{field}:{layerName}";
                    if (!seen.Add(dedupeKey)) continue;

                    rules.Add(new ExtractedPdfRuleDto(
                        Id: $"rule-{rules.Count + 1}",
                        Selected: false,
                        PageNumber: page.Number,
                        SourceLabel: $"Page {page.Number}",
                        ExtractedText: GetExcerpt(combinedText, match),
                        TargetKind: "layer",
                        TargetField: field,
                        TargetValue: layerName,
                        ConfidencePercent: confidencePercent,
                        ConfidenceLevel: confidenceLevel,
                        IsCloudRescanned: page.Source == PdfImportSource.CloudOcr));
                }
            }

            foreach (var (pattern, field, _) in DimensionMatchers)
            {
                foreach (Match match in pattern.Matches(combinedText))
                {
                    var numericText = string.Concat(match.Groups[1].Value.Select(c => (char)('0' + char.GetNumericValue(c))));
                    var dedupeKey = $"default:{field}:{numericText}";
                    if (!seen.Add(dedupeKey)) continue;

                    rules.Add(new ExtractedPdfRuleDto(
                        Id: $"rule-{rules.Count + 1}",
                        Selected: false,
                        PageNumber: page.Number,
                        SourceLabel: $"Page {page.Number}",
                        ExtractedText: GetExcerpt(combinedText, match),
                        TargetKind: "default",
                        TargetField: field,
                        TargetValue: numericText,
                        ConfidencePercent: confidencePercent,
                        ConfidenceLevel: confidenceLevel,
                        IsCloudRescanned: page.Source == PdfImportSource.CloudOcr));
                }
            }
        }

        return rules;
    }
}
