using System.Text.Json.Serialization;

namespace Reviteer.Contracts;

[JsonConverter(typeof(JsonStringEnumConverter<ComplianceAdvisorySeverity>))]
public enum ComplianceAdvisorySeverity { Info, Advisory, Warning }

public sealed record ComplianceAdvisory(
    string RuleCode,
    string CodeReference,
    ComplianceAdvisorySeverity Severity,
    string Title,
    string TitleAr,
    string Message,
    string MessageAr,
    double? MeasuredValue = null,
    double? ThresholdValue = null,
    string? Unit = null,
    IReadOnlyList<string>? ElementIds = null,
    bool IsBlocking = false);

public sealed record ComplianceAdvisoryMetrics(
    double? GroundFloorHeightMm,
    double? MinHabitableCeilingHeightMm,
    double? MinWetAreaCeilingHeightMm,
    double? MinBedroomAreaM2,
    double? SouthWestWwrPercent,
    double? FrontSetbackMm,
    double? SideRearSetbackMm,
    double? GroundCoveragePercent);

public sealed record ComplianceAdvisoryReport(
    string ProfileName,
    string CodeReference,
    IReadOnlyList<ComplianceAdvisory> ComplianceAdvisories,
    ComplianceAdvisoryMetrics Metrics);
