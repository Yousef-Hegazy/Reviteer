using Reviteer.Contracts;
using Reviteer.RevitBridge.Features.ModelBuilder;

namespace Reviteer.RevitBridge.Features.ScheduleGeneration;

public interface IScheduleGenerationPlanner
{
    ScheduleGenerationPlan Plan(ScheduleGenerationRequest request);
}

/// <summary>
/// Deterministic planner for Door, Window, Room, and Wall schedules
/// with field ordering, sorting, and filtering derived from profile/options.
/// </summary>
public sealed class ScheduleGenerationPlanner : IScheduleGenerationPlanner
{
    private static readonly ScheduleCategoryKind[] DefaultOrder =
    [
        ScheduleCategoryKind.Doors,
        ScheduleCategoryKind.Windows,
        ScheduleCategoryKind.Rooms,
        ScheduleCategoryKind.Walls
    ];

    public ScheduleGenerationPlan Plan(ScheduleGenerationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var options = request.Options ?? new DocumentGenerationOptions(true, true, true, true);
        if (!options.GenerateSchedules)
        {
            return new ScheduleGenerationPlan([]);
        }

        var categories = ResolveRequestedCategories(options.ScheduleCategories);
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var definitions = new List<ScheduleDefinition>(categories.Count);

        foreach (var category in categories)
        {
            var rawName = BuildScheduleName(request.Profile, category);
            var safeName = ElementNameResolver.SanitizeRevitName(rawName, $"{category} Schedule");
            var uniqueName = ElementNameResolver.ResolveUniqueName(safeName, usedNames, $"{category} Schedule");

            definitions.Add(category switch
            {
                ScheduleCategoryKind.Doors => CreateDoorSchedule(uniqueName),
                ScheduleCategoryKind.Windows => CreateWindowSchedule(uniqueName),
                ScheduleCategoryKind.Rooms => CreateRoomSchedule(uniqueName),
                ScheduleCategoryKind.Walls => CreateWallSchedule(uniqueName),
                _ => throw new ArgumentOutOfRangeException(nameof(request), category, null)
            });
        }

        return new ScheduleGenerationPlan(definitions);
    }

    private static IReadOnlyList<ScheduleCategoryKind> ResolveRequestedCategories(IReadOnlyList<string>? requested)
    {
        if (requested is null || requested.Count == 0)
        {
            return DefaultOrder;
        }

        var resolved = new List<ScheduleCategoryKind>();
        foreach (var item in requested)
        {
            if (Enum.TryParse<ScheduleCategoryKind>(item, ignoreCase: true, out var parsed)
                && !resolved.Contains(parsed))
            {
                resolved.Add(parsed);
            }
        }

        return resolved.Count > 0 ? resolved : DefaultOrder;
    }

    private static string BuildScheduleName(FirmProfile? profile, ScheduleCategoryKind category)
    {
        var label = category switch
        {
            ScheduleCategoryKind.Doors => "Door Schedule",
            ScheduleCategoryKind.Windows => "Window Schedule",
            ScheduleCategoryKind.Rooms => "Room Schedule",
            ScheduleCategoryKind.Walls => "Wall Schedule",
            _ => $"{category} Schedule"
        };

        return string.IsNullOrWhiteSpace(profile?.RegionalStyle?.RegionCode)
            ? label
            : $"{profile.RegionalStyle.RegionCode} - {label}";
    }

    private static ScheduleDefinition CreateDoorSchedule(string name) => new(
        ScheduleId: "schedule:doors",
        Name: name,
        Category: ScheduleCategoryKind.Doors,
        Fields:
        [
            new("Mark", "Mark", 20),
            new("Level", "Level", 30),
            new("Family and Type", "Type", 50),
            new("Width", "Width (mm)", 25),
            new("Height", "Height (mm)", 25),
            new("Fire Rating", "Fire Rating", 25),
            new("Comments", "Comments", 45)
        ],
        SortOrder:
        [
            new("Level", Ascending: true, ShowHeader: true),
            new("Mark", Ascending: true)
        ],
        Filters:
        [
            new("Width", "GreaterThan", "0")
        ]);

    private static ScheduleDefinition CreateWindowSchedule(string name) => new(
        ScheduleId: "schedule:windows",
        Name: name,
        Category: ScheduleCategoryKind.Windows,
        Fields:
        [
            new("Mark", "Mark", 20),
            new("Level", "Level", 30),
            new("Family and Type", "Type", 50),
            new("Width", "Width (mm)", 25),
            new("Height", "Height (mm)", 25),
            new("Sill Height", "Sill Height (mm)", 25),
            new("Comments", "Comments", 45)
        ],
        SortOrder:
        [
            new("Level", Ascending: true, ShowHeader: true),
            new("Mark", Ascending: true)
        ],
        Filters:
        [
            new("Width", "GreaterThan", "0")
        ]);

    private static ScheduleDefinition CreateRoomSchedule(string name) => new(
        ScheduleId: "schedule:rooms",
        Name: name,
        Category: ScheduleCategoryKind.Rooms,
        Fields:
        [
            new("Number", "Number", 20),
            new("Name", "Name", 45),
            new("Level", "Level", 30),
            new("Area", "Area (m2)", 25),
            new("Perimeter", "Perimeter (mm)", 25),
            new("Comments", "Comments", 45)
        ],
        SortOrder:
        [
            new("Level", Ascending: true, ShowHeader: true),
            new("Number", Ascending: true)
        ],
        Filters:
        [
            new("Area", "GreaterThan", "0")
        ]);

    private static ScheduleDefinition CreateWallSchedule(string name) => new(
        ScheduleId: "schedule:walls",
        Name: name,
        Category: ScheduleCategoryKind.Walls,
        Fields:
        [
            new("Family and Type", "Wall Type", 55),
            new("Base Constraint", "Base Level", 30),
            new("Unconnected Height", "Height (mm)", 25),
            new("Length", "Length (mm)", 25),
            new("Area", "Area (m2)", 25),
            new("Function", "Function", 30),
            new("Comments", "Comments", 45)
        ],
        SortOrder:
        [
            new("Base Constraint", Ascending: true, ShowHeader: true),
            new("Family and Type", Ascending: true)
        ],
        Filters:
        [
            new("Length", "GreaterThan", "0")
        ],
        ItemizeEveryInstance: false);
}
