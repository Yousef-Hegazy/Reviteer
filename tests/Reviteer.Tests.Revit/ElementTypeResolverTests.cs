using Reviteer.RevitBridge.Features.ModelBuilder;
using Xunit;

namespace Reviteer.Tests.Revit;

public sealed class ElementTypeResolverTests
{
    private static double Ft(double mm) => ElementTypeResolver.MillimetresToFeet(mm);

    [Fact]
    public void ResolveWallTypeMatchesExactAndPrefixStrippedExterior200mmWithoutWarning()
    {
        var usedNames = new HashSet<string>(["Exterior 200mm", "Generic - 200mm"], StringComparer.OrdinalIgnoreCase);

        var exactCatalog = new[]
        {
            new WallTypeSnapshot(1, "Basic Wall", "Exterior 200mm", Ft(200), IsBasic: true),
            new WallTypeSnapshot(2, "Basic Wall", "Generic - 200mm", Ft(200), IsBasic: true)
        };
        var exact = ElementTypeResolver.ResolveWallType("  basic wall: exterior 200mm ", null, 200, exactCatalog, usedNames, "wall-000001");
        Assert.Equal(TypeResolutionKind.ExactMatch, exact.Kind);
        Assert.Equal("Exterior 200mm", exact.MatchedType?.Name);
        Assert.Null(exact.Warning);

        var localizedTemplateCatalog = new[]
        {
            new WallTypeSnapshot(10, "Basiswand", "Exterior 200mm", Ft(200), IsBasic: true),
            new WallTypeSnapshot(11, "Basiswand", "Generic - 200mm", Ft(200), IsBasic: true)
        };
        var stripped = ElementTypeResolver.ResolveWallType("Basic Wall: Exterior 200mm", null, 200, localizedTemplateCatalog, usedNames, "wall-000001");
        Assert.Equal(TypeResolutionKind.PrefixStrippedMatch, stripped.Kind);
        Assert.Equal("Exterior 200mm", stripped.MatchedType?.Name);
        Assert.Null(stripped.Warning);
    }

    [Fact]
    public void ResolveWallTypeFallsBackToClosestBasicWallTypeWithinToleranceWithWarning()
    {
        var wallTypes = new[]
        {
            new WallTypeSnapshot(1, "Curtain Wall", "Storefront 200mm", Ft(200), IsBasic: false),
            new WallTypeSnapshot(2, "Basic Wall", "Generic - 150mm", Ft(150), IsBasic: true),
            new WallTypeSnapshot(3, "Basic Wall", "Generic - 200mm", Ft(200), IsBasic: true)
        };
        var usedNames = new HashSet<string>(wallTypes.Select(w => w.Name), StringComparer.OrdinalIgnoreCase);

        var resolution = ElementTypeResolver.ResolveWallType(
            "Basic Wall: Exterior 200mm",
            null,
            200,
            wallTypes,
            usedNames,
            "wall-000001");

        Assert.Equal(TypeResolutionKind.ThicknessOrDimensionMatch, resolution.Kind);
        Assert.Equal(3L, resolution.MatchedType?.ElementId);
        Assert.Equal("Generic - 200mm", resolution.MatchedType?.Name);
        Assert.NotNull(resolution.Warning);
        Assert.Contains("Wall type 'Basic Wall: Exterior 200mm' not found; using 'Generic - 200mm'", resolution.Warning);
    }

    [Fact]
    public void ResolveWallTypeDuplicatesClosestBasicWallSafelyWhenNoTypeMatchesWithinTolerance()
    {
        var wallTypes = new[]
        {
            new WallTypeSnapshot(1, "Basic Wall", "Generic - 150mm", Ft(150), IsBasic: true),
            new WallTypeSnapshot(2, "Basic Wall", "Generic - 300mm", Ft(300), IsBasic: true),
            new WallTypeSnapshot(3, "Basic Wall", "Exterior 220mm", Ft(220), IsBasic: true)
        };
        var usedNames = new HashSet<string>(wallTypes.Select(w => w.Name), StringComparer.OrdinalIgnoreCase);

        var resolution = ElementTypeResolver.ResolveWallType(
            "Basic Wall: Exterior 220mm",
            null,
            225,
            wallTypes,
            usedNames,
            "wall-000002");

        Assert.Equal(TypeResolutionKind.ExactMatch, resolution.Kind);

        var missingNameResolution = ElementTypeResolver.ResolveWallType(
            "Basic Wall: Exterior 225mm",
            null,
            225,
            wallTypes,
            usedNames,
            "wall-000003");

        Assert.Equal(TypeResolutionKind.DuplicateRequested, missingNameResolution.Kind);
        Assert.Equal(3L, missingNameResolution.SourceTypeForDuplication?.ElementId);
        Assert.Equal("Exterior 225mm", missingNameResolution.DuplicatedTypeName);
        Assert.Equal(Ft(225), missingNameResolution.TargetWidthFeet, precision: 6);
        Assert.Contains("Exterior 225mm", usedNames);
        Assert.NotNull(missingNameResolution.Warning);

        // Collision-safe naming when duplicating an already-used name with explicit SourceTypeName:
        var collision = ElementTypeResolver.ResolveWallType(
            "Generic - 150mm",
            "Missing Source Wall",
            180,
            wallTypes,
            usedNames,
            "wall-000004");
        Assert.Equal(TypeResolutionKind.ExactMatch, collision.Kind);

        var dupCollision = ElementTypeResolver.ResolveWallType(
            "Exterior 225mm",
            "Missing Source Wall",
            225,
            wallTypes,
            usedNames,
            "wall-000005");
        Assert.Equal(TypeResolutionKind.DuplicateRequested, dupCollision.Kind);
        Assert.Equal("Exterior 225mm-2", dupCollision.DuplicatedTypeName);
        Assert.NotNull(dupCollision.Warning);
    }

    [Fact]
    public void ResolveFloorTypeHandlesExactPrefixClosestNonFoundationAndMissingCategory()
    {
        var floorTypes = new[]
        {
            new FloorTypeSnapshot(1, "Foundation Slab", "300mm Foundation", Ft(200), IsFoundationSlab: true),
            new FloorTypeSnapshot(2, "Floor", "Generic 150mm", Ft(150), IsFoundationSlab: false),
            new FloorTypeSnapshot(3, "Slab", "Concrete 220mm", Ft(220), IsFoundationSlab: false)
        };

        var stripped = ElementTypeResolver.ResolveFloorType("Floor: Concrete 220mm", 220, floorTypes, "floor-1");
        Assert.Equal(TypeResolutionKind.PrefixStrippedMatch, stripped.Kind);
        Assert.Equal(3L, stripped.MatchedType?.ElementId);
        Assert.Null(stripped.Warning);

        // Requested type missing; foundation slab has exact 200mm thickness, but non-foundation 220mm must be preferred.
        var fallback = ElementTypeResolver.ResolveFloorType("Floor: Missing 200mm", 200, floorTypes, "floor-2");
        Assert.Equal(TypeResolutionKind.ThicknessOrDimensionMatch, fallback.Kind);
        Assert.Equal(3L, fallback.MatchedType?.ElementId);
        Assert.False(fallback.MatchedType!.IsFoundationSlab);
        Assert.Contains("Floor type 'Floor: Missing 200mm' not found; using 'Concrete 220mm'", fallback.Warning);

        // No thickness metadata -> falls back to first non-foundation FloorType.
        var noThicknessTypes = new[]
        {
            new FloorTypeSnapshot(10, "Foundation Slab", "Raft 400mm", null, IsFoundationSlab: true),
            new FloorTypeSnapshot(11, "Floor", "Generic Floor", null, IsFoundationSlab: false)
        };
        var firstNonFoundation = ElementTypeResolver.ResolveFloorType(null, 200, noThicknessTypes, "floor-3");
        Assert.Equal(TypeResolutionKind.FallbackFirstAvailable, firstNonFoundation.Kind);
        Assert.Equal(11L, firstNonFoundation.MatchedType?.ElementId);
        Assert.NotNull(firstNonFoundation.Warning);

        // Zero floor types -> graceful skip.
        var skipped = ElementTypeResolver.ResolveFloorType("Floor: Generic 150mm", 150, [], "floor-4");
        Assert.Equal(TypeResolutionKind.SkippedNoCategory, skipped.Kind);
        Assert.Null(skipped.MatchedType);
        Assert.Equal("[Floors] Skipped floor-4: No floor types loaded in active Revit template.", skipped.Warning);
    }

    [Theory]
    [InlineData(RevitElementCategoryKind.Door, "door-000001", "[Doors] Skipped door-000001: No door families loaded in active Revit template.")]
    [InlineData(RevitElementCategoryKind.Window, "window-000001", "[Windows] Skipped window-000001: No window families loaded in active Revit template.")]
    [InlineData(RevitElementCategoryKind.Column, "col-000001", "[Columns] Skipped col-000001: No column families loaded in active Revit template.")]
    public void ResolveFamilySymbolSkipsGracefullyWithWarningWhenZeroFamiliesInCategory(
        RevitElementCategoryKind category,
        string elementId,
        string expectedWarning)
    {
        var resolution = ElementTypeResolver.ResolveFamilySymbol(
            category,
            "Custom Family: 900x2100",
            900,
            2100,
            [],
            elementId);

        Assert.Equal(TypeResolutionKind.SkippedNoCategory, resolution.Kind);
        Assert.Null(resolution.MatchedSymbol);
        Assert.Equal(expectedWarning, resolution.Warning);
    }

    [Fact]
    public void ResolveFamilySymbolMatchesNamePrefixStrippedClosestDimensionsAndPrimaryColumnCategory()
    {
        var doors = new[]
        {
            new FamilySymbolSnapshot(1, "Single-Flush", "0800 x 2100mm", Ft(800), Ft(2100)),
            new FamilySymbolSnapshot(2, "Single-Flush", "0915 x 2134mm", Ft(915), Ft(2134))
        };

        var strippedDoor = ElementTypeResolver.ResolveFamilySymbol(
            RevitElementCategoryKind.Door,
            "M_Single-Flush: 0915 x 2134mm",
            915,
            2134,
            doors,
            "door-1");
        Assert.Equal(TypeResolutionKind.PrefixStrippedMatch, strippedDoor.Kind);
        Assert.Equal(2L, strippedDoor.MatchedSymbol?.ElementId);
        Assert.Null(strippedDoor.Warning);

        var closestDoor = ElementTypeResolver.ResolveFamilySymbol(
            RevitElementCategoryKind.Door,
            "Missing Door",
            900,
            2100,
            doors,
            "door-2");
        Assert.Equal(TypeResolutionKind.ThicknessOrDimensionMatch, closestDoor.Kind);
        Assert.Equal(2L, closestDoor.MatchedSymbol?.ElementId);
        Assert.Contains("Door family 'Missing Door' not found; using 'Single-Flush: 0915 x 2134mm'", closestDoor.Warning);

        var windowsNoDims = new[]
        {
            new FamilySymbolSnapshot(20, "M_Fixed", "1200 x 1500mm", null, null)
        };
        var fallbackWindow = ElementTypeResolver.ResolveFamilySymbol(
            RevitElementCategoryKind.Window,
            "Custom Window",
            1000,
            1200,
            windowsNoDims,
            "win-1");
        Assert.Equal(TypeResolutionKind.FallbackFirstAvailable, fallbackWindow.Kind);
        Assert.Equal(20L, fallbackWindow.MatchedSymbol?.ElementId);
        Assert.Contains("Window family 'Custom Window' not found; using 'M_Fixed: 1200 x 1500mm'", fallbackWindow.Warning);

        var columns = new[]
        {
            new FamilySymbolSnapshot(30, "Concrete-Rectangular", "300 x 300mm", Ft(300), Ft(300), IsPrimaryCategory: false),
            new FamilySymbolSnapshot(31, "Rectangular Column", "300 x 300mm", Ft(300), Ft(300), IsPrimaryCategory: true)
        };
        var resolvedColumn = ElementTypeResolver.ResolveFamilySymbol(
            RevitElementCategoryKind.Column,
            null,
            300,
            300,
            columns,
            "col-1");
        Assert.Equal(TypeResolutionKind.ThicknessOrDimensionMatch, resolvedColumn.Kind);
        Assert.Equal(31L, resolvedColumn.MatchedSymbol?.ElementId);
        Assert.Null(resolvedColumn.Warning);
    }

    [Fact]
    public void ResolveRoofTypeMatchesThicknessAndHandlesEmptyCatalog()
    {
        var roofTypes = new[]
        {
            new FloorTypeSnapshot(100, "Basic Roof", "Generic - 250mm", Ft(250)),
            new FloorTypeSnapshot(101, "Basic Roof", "Generic - 400mm", Ft(400))
        };

        var matched = ElementTypeResolver.ResolveRoofType(null, 250, roofTypes, "roof-1");
        Assert.Equal(TypeResolutionKind.ThicknessOrDimensionMatch, matched.Kind);
        Assert.Equal(100L, matched.MatchedType?.ElementId);
        Assert.Null(matched.Warning);

        var empty = ElementTypeResolver.ResolveRoofType(null, 250, [], "roof-2");
        Assert.Equal(TypeResolutionKind.SkippedNoCategory, empty.Kind);
        Assert.Null(empty.MatchedType);
        Assert.Contains("[Roofs]", empty.Warning);
    }
}
