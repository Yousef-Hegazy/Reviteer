using Reviteer.Contracts;

namespace Reviteer.RevitBridge.Features.ScheduleGeneration;

public enum ScheduleCategoryKind
{
    Doors,
    Windows,
    Rooms,
    Walls
}

public sealed record ScheduleFieldSpec(
    string FieldName,
    string ColumnHeading,
    double WidthMm = 30.0,
    bool IsHidden = false);

public sealed record ScheduleSortSpec(
    string FieldName,
    bool Ascending = true,
    bool ShowHeader = false,
    bool ShowFooter = false);

public sealed record ScheduleFilterSpec(
    string FieldName,
    string Operator,
    string Value);

public sealed record ScheduleDefinition(
    string ScheduleId,
    string Name,
    ScheduleCategoryKind Category,
    IReadOnlyList<ScheduleFieldSpec> Fields,
    IReadOnlyList<ScheduleSortSpec> SortOrder,
    IReadOnlyList<ScheduleFilterSpec> Filters,
    bool ItemizeEveryInstance = true);

public sealed record ScheduleGenerationRequest(
    DocumentGenerationOptions? Options = null,
    FirmProfile? Profile = null);

public sealed record ScheduleGenerationPlan(
    IReadOnlyList<ScheduleDefinition> Schedules);
