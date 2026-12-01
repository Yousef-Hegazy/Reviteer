using Reviteer.Contracts;
using Reviteer.RevitBridge.Features.ViewGeneration;
using Xunit;

namespace Reviteer.Tests.Revit;

public sealed class ViewGenerationTests
{
    private static SemanticBuildingModel CreateSampleModel() => new()
    {
        ProjectInfo = new ProjectInfo { Name = "Villa Najd" },
        Levels =
        [
            new BuildingLevel("lvl_gf", "Ground Floor", 450),
            new BuildingLevel("lvl_ff", "First Floor", 4050),
            new BuildingLevel("lvl_rf", "Roof", 7450)
        ],
        Walls =
        [
            new WallElement("w1", "lvl_gf", new Point2(0, 0), new Point2(12000, 0), 250, 3600),
            new WallElement("w2", "lvl_gf", new Point2(12000, 0), new Point2(12000, 9000), 250, 3600)
        ]
    };

    [Fact]
    public void PlanGeneratesFloorPlansRoofPlanFourElevationsAndSectionsDeterministically()
    {
        var planner = new ViewGenerationPlanner();
        var model = CreateSampleModel();
        var profile = new FirmProfile
        {
            Name = "KSA Najdi",
            RegionalStyle = new ProfileRegionalStyle("SA-RIYADH", "Riyadh")
        };

        var plan = planner.Plan(new ViewGenerationRequest(model, new DocumentGenerationOptions(true, true, true, true), profile));

        Assert.Equal(3, plan.FloorPlans.Count);
        Assert.Equal("Ground Floor - Floor Plan", plan.FloorPlans[0].Name);
        Assert.Equal("First Floor - Floor Plan", plan.FloorPlans[1].Name);
        Assert.Equal("Roof - Floor Plan", plan.FloorPlans[2].Name);
        Assert.All(plan.FloorPlans, v => Assert.Equal("Reviteer_SA-RIYADH_FloorPlan", v.ViewTemplateName));

        Assert.NotNull(plan.RoofPlan);
        Assert.Equal("Roof - Roof Plan", plan.RoofPlan.Name);
        Assert.Equal("Reviteer_SA-RIYADH_RoofPlan", plan.RoofPlan.ViewTemplateName);

        Assert.NotNull(plan.ElevationMarker);
        Assert.Equal(4, plan.ElevationMarker.Views.Count);
        Assert.Equal(
            [ElevationDirection.North, ElevationDirection.East, ElevationDirection.South, ElevationDirection.West],
            plan.ElevationMarker.Views.Select(v => v.Direction!.Value).ToArray());
        Assert.Equal(6000, plan.ElevationMarker.MarkerOriginMm.X);
        Assert.Equal(4500, plan.ElevationMarker.MarkerOriginMm.Y);

        Assert.Equal(2, plan.Sections.Count);
        Assert.Equal("Section A-A", plan.Sections[0].Name);
        Assert.Equal("Section B-B", plan.Sections[1].Name);
        Assert.Equal("Reviteer_SA-RIYADH_Section", plan.Sections[0].ViewTemplateName);
    }

    [Fact]
    public void PlanRespectsDisabledViewsAndDeduplicatesDuplicateLevelNames()
    {
        var planner = new ViewGenerationPlanner();
        var model = new SemanticBuildingModel
        {
            Levels =
            [
                new BuildingLevel("l1", "Level 1", 0),
                new BuildingLevel("l2", "Level 1", 3400)
            ]
        };

        var options = new DocumentGenerationOptions(
            GenerateFloorPlans: true,
            GenerateElevations: false,
            GenerateSchedules: false,
            GenerateAnnotations: false,
            GenerateRoofPlan: false,
            GenerateSections: 0);

        var plan = planner.Plan(new ViewGenerationRequest(model, options));

        Assert.Equal(2, plan.FloorPlans.Count);
        Assert.NotEqual(plan.FloorPlans[0].Name, plan.FloorPlans[1].Name);
        Assert.Null(plan.RoofPlan);
        Assert.Null(plan.ElevationMarker);
        Assert.Empty(plan.Sections);
    }
}
