using Reviteer.Contracts;
using Reviteer.RevitBridge.Features.ScheduleGeneration;
using Xunit;

namespace Reviteer.Tests.Revit;

public sealed class ScheduleGenerationTests
{
    [Fact]
    public void PlanGeneratesAllFourSchedulesWithDeterministicFieldsAndSorting()
    {
        var planner = new ScheduleGenerationPlanner();
        var profile = new FirmProfile
        {
            Name = "KSA",
            RegionalStyle = new ProfileRegionalStyle("SA-RIYADH", "Riyadh")
        };

        var plan = planner.Plan(new ScheduleGenerationRequest(
            new DocumentGenerationOptions(true, true, true, true),
            profile));

        Assert.Equal(4, plan.Schedules.Count);
        Assert.Equal(
            [ScheduleCategoryKind.Doors, ScheduleCategoryKind.Windows, ScheduleCategoryKind.Rooms, ScheduleCategoryKind.Walls],
            plan.Schedules.Select(s => s.Category).ToArray());

        var doors = plan.Schedules[0];
        Assert.Equal("SA-RIYADH - Door Schedule", doors.Name);
        Assert.Equal("Mark", doors.Fields[0].FieldName);
        Assert.Equal("Level", doors.SortOrder[0].FieldName);
        Assert.True(doors.SortOrder[0].ShowHeader);
        Assert.True(doors.ItemizeEveryInstance);

        var walls = plan.Schedules[3];
        Assert.False(walls.ItemizeEveryInstance);
        Assert.Contains(walls.Fields, f => f.FieldName == "Unconnected Height");
    }

    [Fact]
    public void PlanRespectsScheduleCategoriesFilterAndDisabledFlag()
    {
        var planner = new ScheduleGenerationPlanner();

        var disabled = planner.Plan(new ScheduleGenerationRequest(
            new DocumentGenerationOptions(true, true, false, true)));
        Assert.Empty(disabled.Schedules);

        var filtered = planner.Plan(new ScheduleGenerationRequest(
            new DocumentGenerationOptions(
                true, true, true, true,
                ScheduleCategories: ["Rooms", "Doors", "Rooms"])));

        Assert.Equal(2, filtered.Schedules.Count);
        Assert.Equal(ScheduleCategoryKind.Rooms, filtered.Schedules[0].Category);
        Assert.Equal(ScheduleCategoryKind.Doors, filtered.Schedules[1].Category);
    }
}
