using Reviteer.Contracts;
using Reviteer.RevitBridge.Features.ModelBuilder;
using Xunit;

namespace Reviteer.Tests.Revit.Features.ModelBuilder;

public sealed class ModelBuildPlanTests
{
    [Fact]
    public void OrdersPassesAndElementsDeterministically()
    {
        var model = new SemanticBuildingModel
        {
            Levels = [new("b", "B", 100), new("a", "A", 0)],
            Walls = [new("w", "a", new(0, 0), new(1000, 0), 100, 3000)],
            FloorSlabs = [new("s", "a", [new(0, 0), new(2000, 0), new(2000, 2000), new(0, 2000)], 200)],
            Roofs = [new("rf", "b", [new(0, 0), new(2000, 0), new(2000, 2000), new(0, 2000)], 250, 2.0) { HasConfirmedSlope = true }],
            ShaftOpenings = [new("sh", "a", [new(500, 500), new(1000, 500), new(1000, 1000), new(500, 1000)], 3600) { TopLevelId = "b" }],
            Stairs = [new("st", "a", [new(0, 0), new(2400, 0), new(2400, 4800), new(0, 4800)], 1150, 165.4, 300, 26) { TopLevelId = "b" }],
            Rooms = [new("r", "a", "Majlis", [new(0, 0), new(1000, 0), new(1000, 1000)]) { Number = "101" }],
            TextNotes =
            [
                new("tn-2", "b", "غرفة", new(500, 500), 90, 250, TextHorizontalJustification.Center, TextVerticalJustification.Middle),
                new("tn-1", "a", "Majlis", new(200, 200), 45, 220)
            ]
        };
        var plan = ModelBuildPlan.Create(model);
        Assert.Equal(Enum.GetValues<ModelBuildPass>(), plan.Select(x => x.Pass));
        Assert.Equal(["a", "b"], plan[0].Elements.Cast<BuildingLevel>().Select(x => x.Id));
        Assert.Equal(["rf"], plan.Single(p => p.Pass == ModelBuildPass.Roofs).Elements.Cast<RoofElement>().Select(x => x.Id));
        Assert.Equal(["sh"], plan.Single(p => p.Pass == ModelBuildPass.Shafts).Elements.Cast<ShaftOpeningElement>().Select(x => x.Id));
        Assert.Equal(["st"], plan.Single(p => p.Pass == ModelBuildPass.Stairs).Elements.Cast<StairElement>().Select(x => x.Id));
        Assert.Equal(["tn-1", "tn-2"], plan[^1].Elements.Cast<TextNoteElement>().Select(x => x.Id));
    }

    [Fact]
    public void UnsupportedElementPasses_ReportBeamsRampsAndCeilingsAsSkipped()
    {
        var square = new Point2[] { new(0, 0), new(1000, 0), new(1000, 1000), new(0, 1000) };
        var model = new SemanticBuildingModel
        {
            Levels = [new("a", "A", 0)],
            Beams = [new("b1", "a", new(0, 0, 0), new(1000, 0, 0), 200, 400)],
            Ramps = [new("r1", "a", square, 1000, 200), new("r2", "a", square, 1000, 200)],
            Ceilings = [new("c1", "a", square, 2700, 20)]
        };

        var passes = Reviteer.RevitBridge.Features.ModelBuilder.ModelBuilder.UnsupportedElementPasses(model);

        Assert.Equal(["Beams", "Ramps", "Ceilings"], passes.Select(p => p.PassName));
        Assert.Equal([1, 2, 1], passes.Select(p => p.SkippedCount));
        Assert.All(passes, p => { Assert.Equal(0, p.CreatedCount); Assert.Single(p.Warnings); });
        Assert.Empty(Reviteer.RevitBridge.Features.ModelBuilder.ModelBuilder.UnsupportedElementPasses(new SemanticBuildingModel()));
    }

    [Fact]
    public void RejectsDuplicateIdsAndUnknownReferences()
    {
        Assert.Throws<ArgumentException>(() => ModelBuildPlan.Create(new SemanticBuildingModel
        {
            Levels = [new("same", "A", 0)],
            Grids = [new("same", "1", new(0, 0), new(1, 1))]
        }));
        Assert.Throws<ArgumentException>(() => ModelBuildPlan.Create(new SemanticBuildingModel
        {
            Walls = [new("wall", "missing", new(0, 0), new(1, 0), 100, 3000)]
        }));
        Assert.Throws<ArgumentException>(() => ModelBuildPlan.Create(new SemanticBuildingModel
        {
            TextNotes = [new("tn-bad", "missing", "Note", new(0, 0))]
        }));
        Assert.Throws<ArgumentException>(() => ModelBuildPlan.Create(new SemanticBuildingModel
        {
            Levels = [new("a", "A", 0)],
            Stairs = [new("st-bad", "a", [new(0, 0), new(2400, 0), new(2400, 4800), new(0, 4800)], 1150, 165, 300, 26) { TopLevelId = "missing" }]
        }));
    }
}
