using Reviteer.Contracts;
using Reviteer.RevitBridge.Features.ScheduleGeneration;
using Reviteer.RevitBridge.Features.SheetPacking;
using Reviteer.RevitBridge.Features.ViewGeneration;
using Xunit;

namespace Reviteer.Tests.Revit;

public sealed class SheetPackingTests
{
    [Fact]
    public void PackCandidatesPacksWithinA1UsableBoundsWithoutOverlapsOrOverflow()
    {
        var planner = new SheetPackingPlanner();
        var titleblock = SheetPackingPlanner.ResolveTitleblockSpec(
            new DocumentGenerationOptions(true, true, true, true, SheetTitleblock: "Reviteer_A1_Metric_KSA"));

        var candidates = Enumerable.Range(1, 10)
            .Select(i => new SheetViewportCandidate(
                $"view:{i}",
                $"View {i}",
                i <= 4 ? SheetViewportItemKind.FloorPlan : SheetViewportItemKind.Elevation,
                220,
                160))
            .ToArray();

        var plan = planner.PackCandidates(candidates, titleblock);

        Assert.True(plan.Sheets.Count >= 2);
        var usable = titleblock.UsableBoundsMm;

        foreach (var sheet in plan.Sheets)
        {
            foreach (var vp in sheet.Viewports)
            {
                Assert.True(vp.PlacementMm.MinX >= usable.MinX - 1e-6);
                Assert.True(vp.PlacementMm.MinY >= usable.MinY - 1e-6);
                Assert.True(vp.PlacementMm.MaxX <= usable.MaxX + 1e-6);
                Assert.True(vp.PlacementMm.MaxY <= usable.MaxY + 1e-6);
            }

            for (var i = 0; i < sheet.Viewports.Count; i++)
            {
                for (var j = i + 1; j < sheet.Viewports.Count; j++)
                {
                    Assert.False(sheet.Viewports[i].PlacementMm.Intersects(sheet.Viewports[j].PlacementMm));
                }
            }
        }
    }

    [Fact]
    public void PlanSupportsA3TitleblockFromFirmProfileAndPacksViewsAndSchedules()
    {
        var viewPlanner = new ViewGenerationPlanner();
        var schedulePlanner = new ScheduleGenerationPlanner();
        var sheetPlanner = new SheetPackingPlanner();

        var model = new SemanticBuildingModel
        {
            Levels =
            [
                new BuildingLevel("l1", "Ground", 0),
                new BuildingLevel("l2", "First", 3400)
            ],
            Walls = [new WallElement("w1", "l1", new Point2(0, 0), new Point2(10000, 0), 200, 3400)]
        };

        var profile = new FirmProfile
        {
            RegionalStyle = new ProfileRegionalStyle("SA-RIYADH", "Riyadh", SheetTemplate: "Reviteer_A3_Metric_KSA")
        };
        var options = new DocumentGenerationOptions(true, true, true, true, GenerateSheets: true);

        var viewPlan = viewPlanner.Plan(new ViewGenerationRequest(model, options, profile));
        var schedPlan = schedulePlanner.Plan(new ScheduleGenerationRequest(options, profile));
        var sheetPlan = sheetPlanner.Plan(viewPlan, schedPlan, options, profile);

        Assert.Equal(SheetPaperSize.A3, sheetPlan.Titleblock.PaperSize);
        Assert.Equal(420.0, sheetPlan.Titleblock.SheetWidthMm);
        Assert.Equal(297.0, sheetPlan.Titleblock.SheetHeightMm);
        Assert.True(sheetPlan.Sheets.Count >= 2);
        Assert.Equal("A-101", sheetPlan.Sheets[0].SheetNumber);
    }
}
