using Reviteer.Contracts;
using Reviteer.RevitBridge.Features.AnnotationPrototype;
using Reviteer.RevitBridge.Features.DimensionAndTag;
using Xunit;

namespace Reviteer.Tests.Revit;

public sealed class DimensionAndTagTests
{
    [Fact]
    public void PlanProducesDeterministicTieredChainsAndZeroTagCollisions()
    {
        var options = new AnnotationPrototypeOptions();
        var planner = new DimensionAndTagPlanner(
            new ChainedDimensionLineBuilder(options),
            new CollisionCheckedTagPlacer(options));

        var model = new SemanticBuildingModel
        {
            Levels = [new BuildingLevel("lvl_1", "Ground", 0)],
            Grids =
            [
                new GridLine("g1", "A", new Point2(0, -1000), new Point2(0, 9000)),
                new GridLine("g2", "B", new Point2(6000, -1000), new Point2(6000, 9000))
            ],
            Walls =
            [
                new WallElement("w1", "lvl_1", new Point2(0, 0), new Point2(6000, 0), 200, 3400),
                new WallElement("w2", "lvl_1", new Point2(6000, 0), new Point2(6000, 8000), 200, 3400),
                new WallElement("w3", "lvl_1", new Point2(0, 4000), new Point2(6000, 4000), 150, 3400)
            ],
            Openings =
            [
                new OpeningElement("d1", "w3", OpeningKind.Door, new Point2(3000, 4000), 900, 2100, 0),
                new OpeningElement("win1", "w1", OpeningKind.Window, new Point2(3000, 0), 1200, 1200, 1000)
            ],
            Rooms =
            [
                new RoomElement("r1", "lvl_1", "Living", [new Point2(0, 0), new Point2(6000, 0), new Point2(6000, 4000), new Point2(0, 4000)])
            ],
            Columns =
            [
                new ColumnElement("c1", "lvl_1", new Point2(0, 0), ColumnShape.Rectangular, 300, 300, 3400)
            ]
        };

        var planA = planner.Plan(model);
        var planB = planner.Plan(model);

        Assert.Single(planA.LevelPlans);
        Assert.True(planA.TotalChains > 0);
        Assert.Equal(6, planA.TotalTags); // 1 room + 2 openings + 3 walls
        Assert.Equal(0, planA.UnresolvedOverlapCount);

        var tags = planA.LevelPlans[0].TagPlacements;
        for (var i = 0; i < tags.Count; i++)
        {
            for (var j = i + 1; j < tags.Count; j++)
            {
                Assert.False(tags[i].PlacedBoundsMm.Intersects(tags[j].PlacedBoundsMm));
            }
        }

        Assert.Equal(
            planA.LevelPlans[0].TagPlacements.Select(t => t.PlacedCenterMm),
            planB.LevelPlans[0].TagPlacements.Select(t => t.PlacedCenterMm));
    }
}
