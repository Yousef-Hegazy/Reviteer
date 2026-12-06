#if REVIT_API_AVAILABLE
using Autodesk.Revit.DB;
using Reviteer.RevitBridge.Features.ModelBuilder;

namespace Reviteer.RevitBridge.Features.ScheduleGeneration;

public sealed class RevitScheduleGenerationAdapter
{
    public IReadOnlyList<ViewSchedule> CreateSchedules(
        Document doc,
        ScheduleGenerationPlan plan,
        ICollection<string> warnings)
    {
        ArgumentNullException.ThrowIfNull(doc);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(warnings);

        var usedNames = new FilteredElementCollector(doc)
            .OfClass(typeof(View))
            .Cast<View>()
            .Select(v => v.Name)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var created = new List<ViewSchedule>(plan.Schedules.Count);
        foreach (var def in plan.Schedules)
        {
            var category = MapCategory(def.Category);
            var schedule = ViewSchedule.CreateSchedule(doc, new ElementId(category));
            usedNames.Remove(schedule.Name);
            var uniqueName = ElementNameResolver.ResolveUniqueName(def.Name, usedNames, $"{def.Category} Schedule");
            RevitParameterHelper.TrySetName(schedule, uniqueName, "Schedule", def.ScheduleId, warnings);

            var schedDef = schedule.Definition;
            schedDef.IsItemized = def.ItemizeEveryInstance;

            var availableFields = schedDef.GetSchedulableFields()
                .ToDictionary(f => f.GetName(doc), f => f, StringComparer.OrdinalIgnoreCase);

            var addedByName = new Dictionary<string, ScheduleField>(StringComparer.OrdinalIgnoreCase);
            foreach (var fieldSpec in def.Fields)
            {
                if (!availableFields.TryGetValue(fieldSpec.FieldName, out var schedulable))
                {
                    continue;
                }

                var added = schedDef.AddField(schedulable);
                added.ColumnHeading = fieldSpec.ColumnHeading;
                added.IsHidden = fieldSpec.IsHidden;
                addedByName[fieldSpec.FieldName] = added;
            }

            foreach (var sortSpec in def.SortOrder)
            {
                if (!addedByName.TryGetValue(sortSpec.FieldName, out var field))
                {
                    continue;
                }

                var sortField = new ScheduleSortGroupField(
                    field.FieldId,
                    sortSpec.Ascending ? ScheduleSortOrder.Ascending : ScheduleSortOrder.Descending)
                {
                    ShowHeader = sortSpec.ShowHeader,
                    ShowFooter = sortSpec.ShowFooter
                };
                schedDef.AddSortGroupField(sortField);
            }

            foreach (var filterSpec in def.Filters)
            {
                if (!addedByName.TryGetValue(filterSpec.FieldName, out var field))
                {
                    continue;
                }

                if (string.Equals(filterSpec.Operator, "GreaterThan", StringComparison.OrdinalIgnoreCase)
                    && double.TryParse(filterSpec.Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var numericValue))
                {
                    schedDef.AddFilter(new ScheduleFilter(field.FieldId, ScheduleFilterType.GreaterThan, numericValue));
                }
            }

            created.Add(schedule);
        }

        return created;
    }

    private static BuiltInCategory MapCategory(ScheduleCategoryKind kind) => kind switch
    {
        ScheduleCategoryKind.Doors => BuiltInCategory.OST_Doors,
        ScheduleCategoryKind.Windows => BuiltInCategory.OST_Windows,
        ScheduleCategoryKind.Rooms => BuiltInCategory.OST_Rooms,
        ScheduleCategoryKind.Walls => BuiltInCategory.OST_Walls,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
    };
}
#endif
