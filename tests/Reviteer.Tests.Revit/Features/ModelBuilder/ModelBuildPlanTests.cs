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
            Walls = [new("w", "a", new(0, 0), new(1000, 0), 100, 3000)]
        };
        var plan = ModelBuildPlan.Create(model);
        Assert.Equal(Enum.GetValues<ModelBuildPass>(), plan.Select(x => x.Pass));
        Assert.Equal(["a", "b"], plan[0].Elements.Cast<BuildingLevel>().Select(x => x.Id));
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
    }
}
