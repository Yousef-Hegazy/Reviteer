using System.Text.Json;
using System.Text.RegularExpressions;
using Reviteer.Contracts;
using Reviteer.Enrichment.Features.DeterministicMapping;

namespace Reviteer.Desktop.Features.ScopedMcp;

public sealed class McpToolException(string errorCode, string message) : InvalidOperationException(message)
{
    public string ErrorCode { get; } = errorCode;
}

internal static partial class ScopedMcpInputGuard
{
    public static readonly JsonSerializerOptions WebInputOptions = new(System.Text.Json.JsonSerializerDefaults.Web);
    public const int DefaultMaxItems = 50;
    public const int MaxAllowedItems = 100;
    public const int MaxProposalsPerCall = 50;
    public const int MaxTextWarningsOrErrors = 25;

    private static readonly HashSet<string> AllowedCategories = new(
        LayerSuggestions.SupportedRevitCategories.Append("Ignore").Append("HeightAnnotations").Append("TextNotes"),
        StringComparer.OrdinalIgnoreCase);

    /// <summary>Canonical casing of an allowed category (downstream comparisons are case-sensitive); the input when unknown.</summary>
    public static string CanonicalCategory(string? category) =>
        category is not null && AllowedCategories.TryGetValue(category.Trim(), out var canonical) ? canonical : category ?? string.Empty;

    [GeneratedRegex(@"[A-Za-z]:\\[^\s\""']+")]
    private static partial Regex WindowsDrivePathRegex();

    [GeneratedRegex(@"\\\\[^\s\""']+")]
    private static partial Regex UncPathRegex();

    public static string ValidateOpaqueId(string? value, string errorCode, string fieldName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new McpToolException(errorCode, $"{fieldName} is required.");
        }

        var trimmed = value.Trim();
        if (trimmed.Length > 128
            || trimmed.Contains('\\', StringComparison.Ordinal)
            || trimmed.Contains('/', StringComparison.Ordinal)
            || trimmed.Contains(':', StringComparison.Ordinal)
            || trimmed.Contains("..", StringComparison.Ordinal)
            || trimmed.Any(char.IsControl))
        {
            throw new McpToolException(errorCode, $"Invalid {fieldName} format.");
        }

        return trimmed;
    }

    public static int ClampLimit(int requested, int max = MaxAllowedItems) =>
        requested <= 0 ? Math.Min(DefaultMaxItems, max) : Math.Clamp(requested, 1, max);

    public static int ClampOffset(int requested) => Math.Max(0, requested);

    public static string SanitizeText(string? value, int maxLength = 240)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var cleaned = new string(value.Trim().Where(ch => !char.IsControl(ch)).ToArray());
        return cleaned.Length <= maxLength ? cleaned : cleaned[..maxLength];
    }

    public static string RedactPaths(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var redacted = WindowsDrivePathRegex().Replace(value, "<local-path>");
        redacted = UncPathRegex().Replace(redacted, "<local-path>");
        return SanitizeText(redacted, 300);
    }

    public static (bool IsValid, string? RejectionReason) ValidateProposalSchema(McpMappingProposalInput proposal)
    {
        if (string.IsNullOrWhiteSpace(proposal.CadLayer) || proposal.CadLayer.Length > 128 || proposal.CadLayer.Any(char.IsControl))
        {
            return (false, "Invalid CAD layer name.");
        }

        if (!proposal.ApplyToLayer && (string.IsNullOrWhiteSpace(proposal.ElementId) || proposal.ElementId.Length > 128 || proposal.ElementId.Any(char.IsControl)))
        {
            return (false, "ElementId is required when ApplyToLayer is false.");
        }

        if (string.IsNullOrWhiteSpace(proposal.Category) || !AllowedCategories.Contains(proposal.Category))
        {
            return (false, $"Unsupported Revit category '{SanitizeText(proposal.Category, 48)}'.");
        }

        if (string.IsNullOrWhiteSpace(proposal.Family) || proposal.Family.Length > 128 || proposal.Family.Any(char.IsControl))
        {
            return (false, "Family name is required.");
        }

        if (string.IsNullOrWhiteSpace(proposal.LevelName) || proposal.LevelName.Length > 128 || proposal.LevelName.Any(char.IsControl))
        {
            return (false, "LevelName is required.");
        }

        if (!double.IsFinite(proposal.HeightMm) || proposal.HeightMm <= 0 || proposal.HeightMm > 100_000)
        {
            return (false, "HeightMm must be finite and within (0, 100000].");
        }

        if (!double.IsFinite(proposal.SillMm) || proposal.SillMm < 0 || proposal.SillMm > 50_000)
        {
            return (false, "SillMm must be finite and within [0, 50000].");
        }

        return (true, null);
    }
}
