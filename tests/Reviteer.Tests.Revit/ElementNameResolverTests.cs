using Reviteer.Contracts;
using Reviteer.RevitBridge.Features.ModelBuilder;
using Xunit;

namespace Reviteer.Tests.Revit;

public sealed class ElementNameResolverTests
{
    [Fact]
    public void ResolveLevel_ReusesExistingTemplateLevelByName_CaseInsensitive_AndUpdatesElevationWhenDifferent()
    {
        var existingLevels = new[]
        {
            new ExistingLevelSnapshot(101, "Level 1", 0.0),
            new ExistingLevelSnapshot(102, "Level 2", 4000.0 / 304.8)
        };
        var usedNames = new HashSet<string>(["Level 1", "Level 2"], StringComparer.OrdinalIgnoreCase);
        var claimedIds = new HashSet<long>();

        var resolution = ElementNameResolver.ResolveLevel(
            "level 1",
            300.0 / 304.8,
            existingLevels,
            usedNames,
            claimedIds);

        Assert.Equal(LevelResolutionKind.ReuseByName, resolution.Kind);
        Assert.Equal(101L, resolution.ExistingElementId);
        Assert.Equal("Level 1", resolution.ResolvedName);
        Assert.True(resolution.ShouldUpdateElevation);
        Assert.False(resolution.ShouldRename);
        Assert.Null(resolution.Warning);
        Assert.Contains(101L, claimedIds);
    }

    [Fact]
    public void ResolveLevel_ReusesUnclaimedTemplateLevelAtSameElevation_AndRenamesWhenDesiredNameIsFree()
    {
        var existingLevels = new[]
        {
            new ExistingLevelSnapshot(101, "Level 1", 0.0)
        };
        var usedNames = new HashSet<string>(["Level 1"], StringComparer.OrdinalIgnoreCase);
        var claimedIds = new HashSet<long>();

        var resolution = ElementNameResolver.ResolveLevel(
            "Level 01 Ground",
            0.0002,
            existingLevels,
            usedNames,
            claimedIds);

        Assert.Equal(LevelResolutionKind.ReuseByElevation, resolution.Kind);
        Assert.Equal(101L, resolution.ExistingElementId);
        Assert.Equal("Level 01 Ground", resolution.ResolvedName);
        Assert.True(resolution.ShouldRename);
        Assert.Null(resolution.Warning);
        Assert.Contains("Level 01 Ground", usedNames);
        Assert.DoesNotContain("Level 1", usedNames);
    }

    [Fact]
    public void ResolveUniqueName_DeduplicatesDuplicateAndBlankGridLabelsDeterministically()
    {
        var usedGridNames = new HashSet<string>(["A"], StringComparer.OrdinalIgnoreCase);

        var secondA = ElementNameResolver.ResolveUniqueName("a", usedGridNames, fallbackPrefix: "G");
        var thirdA = ElementNameResolver.ResolveUniqueName("A", usedGridNames, fallbackPrefix: "G");
        var blank1 = ElementNameResolver.ResolveUniqueName("   ", usedGridNames, fallbackPrefix: "G");
        var blank2 = ElementNameResolver.ResolveUniqueName(null, usedGridNames, fallbackPrefix: "G");

        Assert.Equal("a-2", secondA);
        Assert.Equal("A-3", thirdA);
        Assert.Equal("G1", blank1);
        Assert.Equal("G2", blank2);
    }

    [Fact]
    public void ResolveUniqueName_DisambiguatesDuplicateTypeAndViewNamesWithoutThrowing()
    {
        var usedTypeNames = new HashSet<string>(["Exterior 200mm", "Exterior 200mm-2"], StringComparer.OrdinalIgnoreCase);
        var resolvedType = ElementNameResolver.ResolveUniqueName("Exterior 200mm", usedTypeNames, fallbackPrefix: "WallType");

        var usedViewNames = new HashSet<string>(["Level 1"], StringComparer.OrdinalIgnoreCase);
        var resolvedView = ElementNameResolver.ResolveUniqueName("Level 1", usedViewNames, fallbackPrefix: "FloorPlan");

        Assert.Equal("Exterior 200mm-3", resolvedType);
        Assert.Equal("Level 1-2", resolvedView);
    }

    [Fact]
    public void FormatPassError_IncludesPassNameElementContextAndExceptionMessage()
    {
        var grid = new GridLine("grid-1", "1", new Point2(0, 0), new Point2(5000, 0));
        var ex = new ArgumentException("Name must be unique.", "name");

        var message = ElementNameResolver.FormatPassError(ModelBuildPass.Grids, grid, ex);

        Assert.StartsWith("[Grids] Failed on grid '1' (grid-1):", message);
        Assert.Contains("Name must be unique.", message);
    }
}
