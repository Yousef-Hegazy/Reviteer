using Reviteer.Contracts;
using Reviteer.RevitBridge.Features.ModelBuilder;
using Xunit;

namespace Reviteer.Tests.Revit.Features.ModelBuilder;

public sealed class LevelConstraintTests
{
    private static readonly Dictionary<string, BuildingLevel> Levels = new()
    {
        ["ground"] = new("ground", "Ground", 450),
        ["upper"] = new("upper", "Upper", 4050)
    };

    [Fact]
    public void PlansOffsetsFromResolvedHeightAndLevelElevations()
    {
        Assert.Equal(new("ground", "upper", 0, -300), LevelConstraintPlanner.Create(Levels, "ground", "upper", 3300));
        Assert.Equal(new("ground", "upper", 0, 200), LevelConstraintPlanner.Create(Levels, "ground", "upper", 3800));
        Assert.Equal(new("ground", "ground", 0, 3300), LevelConstraintPlanner.Create(Levels, "ground", null, 3300));
    }

    [Fact]
    public void RejectsUnknownReversedOrInvalidConstraints()
    {
        Assert.Throws<ArgumentException>(() => LevelConstraintPlanner.Create(Levels, "ground", "missing", 3300));
        Assert.Throws<ArgumentException>(() => LevelConstraintPlanner.Create(Levels, "upper", "ground", 3300));
        Assert.Throws<ArgumentException>(() => LevelConstraintPlanner.Create(Levels, "ground", "upper", double.NaN));
    }

    [Fact]
    public void BuildPlanRejectsMissingTopForWallsAndColumns()
    {
        var model = new SemanticBuildingModel { Levels = [Levels["ground"]], Walls = [new WallElement("w", "ground", new(0, 0), new(1, 0), 100, 3000) { TopLevelId = "missing" }] };
        Assert.Throws<ArgumentException>(() => ModelBuildPlan.Create(model));
        model = model with { Walls = [], Columns = [new ColumnElement("c", "ground", new(0, 0), ColumnShape.Rectangular, 100, 100, 3000) { TopLevelId = "missing" }] };
        Assert.Throws<ArgumentException>(() => ModelBuildPlan.Create(model));
    }
}
