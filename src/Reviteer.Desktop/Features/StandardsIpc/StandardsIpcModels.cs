using Reviteer.Contracts;

namespace Reviteer.Desktop.Features.StandardsIpc;

public sealed record StandardsProfileItemDto(
    string Id,
    string Category,
    string Version,
    bool IsReadOnlyPreset,
    FirmProfile Profile);

public sealed record SaveStandardsProfileRequest(
    string? Id = null,
    string Name = "",
    string? Version = null,
    string? BasePresetId = null,
    FirmProfileDefaults? Defaults = null,
    ComplianceAdvisoryRules? ComplianceAdvisories = null,
    FirmProfileLayerMappings? LayerMappings = null,
    IReadOnlyDictionary<string, string>? FamilyBindings = null,
    string? FallbackFamily = null);

public sealed record DeleteStandardsProfileRequest(string ProfileId);

public sealed record ImportPdfStandardsRequest(
    string? FilePath = null,
    bool CloudConsent = false);

public sealed record ExtractedPdfRuleDto(
    string Id,
    bool Selected,
    int PageNumber,
    string SourceLabel,
    string ExtractedText,
    string TargetKind,
    string TargetField,
    string TargetValue,
    int ConfidencePercent,
    string ConfidenceLevel,
    bool IsCloudRescanned = false);

public sealed record PdfImportExtractionResultDto(
    string FileName,
    string FilePath,
    bool UsedCloudOcr,
    int? CloudChecksRemaining,
    IReadOnlyList<ExtractedPdfRuleDto> Rules,
    bool CloudOcrAvailable = false);

public sealed record RecheckCloudOcrRequest(
    string FilePath,
    IReadOnlyList<int>? PageNumbers = null,
    bool CloudConsent = false);

public sealed record ConfirmPdfRulesRequest(
    string ProfileId,
    string FileName,
    IReadOnlyList<ExtractedPdfRuleDto> Rules);
