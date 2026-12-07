#if MAPPING_TESTS
using System.Text;
using System.Text.Json;
using Reviteer.Contracts;
using Reviteer.Enrichment.Features.DeterministicMapping;
using Reviteer.Standards.Features.ProfileLoader;
using Xunit;

namespace Reviteer.Enrichment.Features.DeterministicMapping.Tests;

public sealed class MappingTests
{
    [Theory]
    [InlineData("E-B-FURR", "Walls")]
    [InlineData("E-F-DOOR", "Doors")]
    [InlineData("A-DOOR-TRIM", "Ignore")]
    [InlineData("A-DOOR-3D", "Review")]
    [InlineData("A-GLAZ", "Windows")]
    [InlineData("S-COLM", "Columns")]
    [InlineData("S-SLAB", "Floors")]
    [InlineData("A-ROOM", "Rooms")]
    [InlineData("A-STEP", "Review")]
    [InlineData("S-AXIS", "Review")]
    [InlineData("A-FURN", "Ignore")]
    [InlineData("DEFPOINTS", "Ignore")]
    [InlineData("unknown", "Review")]
    public void SuggestsCategoriesWithoutMappingLayers(string layer, string expected) =>
        Assert.Equal(expected, LayerSuggestions.Classify(layer));
    [Fact]
    public async Task LoaderSupportsExistingProfilesAndRejectsInvalidSchema()
    {
        var loader = new FirmProfileLoader();
        await using var valid = StreamOf("""{ "name": "Office", "layerMappings": { "doors": ["A-DOOR"] } }""");
        var profile = await loader.LoadAsync(valid);
        Assert.Equal("Default", profile.FallbackFamily);
        Assert.Equal(3600, profile.Defaults.FloorToFloorGroundMm);
        await using var invalid = StreamOf("""{ "name": "Office", "layerMappings": { "doors": ["A"], "windows": ["a"] } }""");
        await Assert.ThrowsAsync<JsonException>(() => loader.LoadAsync(invalid));
        await using var unknown = StreamOf("""{ "name": "Office", "unexpected": true }""");
        await Assert.ThrowsAsync<JsonException>(() => loader.LoadAsync(unknown));
    }

    [Fact]
    public void MapperMatchesExactlyAndOrdersIndependentlyOfInput()
    {
        var profile = new FirmProfile
        {
            Name = "Office",
            LayerMappings = new() { Doors = ["A-DOOR"], Windows = ["A-WINDOW"] },
            FamilyBindings = new Dictionary<string, string> { ["doors"] = "Door family" },
            FallbackFamily = "Fallback"
        };
        var mapper = new DeterministicRuleMapper();
        var results = mapper.Map(profile, ["z", "a-window", "a-door-extra", "a-door"]);
        Assert.Equal(new[] { "a-door", "a-door-extra", "a-window", "z" }, results.Select(x => x.Layer));
        Assert.Equal(new LayerMappingResult("a-door", "Doors", "Door family", false, false), results[0]);
        Assert.Equal(new LayerMappingResult("a-door-extra", "Unmapped", "Fallback", true, true), results[1]);
        Assert.Equal(new LayerMappingResult("a-window", "Windows", "Fallback", false, true), results[2]);
        Assert.Equal(results, mapper.Map(profile, ["a-door", "z", "a-window", "a-door-extra"]));
    }

    [Fact]
    public void MapperRecognisesWildcardAndRegexAliasesAfterExactNames()
    {
        var profile = new FirmProfile
        {
            Name = "Office",
            LayerMappings = new()
            {
                WallsExterior = ["A-WALL-EXT"], WallsInterior = ["WALL*", "*WALL*"], Rooms = ["re:ROOM[0-9]+"],
                HeightAnnotations = ["HH", "HGT*"]
            },
            FamilyBindings = new Dictionary<string, string>(),
            FallbackFamily = "Fallback"
        };
        var results = new DeterministicRuleMapper().Map(profile, ["WALLG", "x-wall-y", "A-WALL-EXT", "room12", "HH", "hgt-2", "ROOMS"]);
        string CategoryOf(string layer) => results.Single(x => x.Layer == layer).Category;
        Assert.Equal("WallsInterior", CategoryOf("WALLG"));
        Assert.Equal("WallsInterior", CategoryOf("x-wall-y"));
        Assert.Equal("WallsExterior", CategoryOf("A-WALL-EXT"));
        Assert.Equal("Rooms", CategoryOf("room12"));
        Assert.Equal("Unmapped", CategoryOf("ROOMS"));
        Assert.Equal("HeightAnnotations", CategoryOf("HH"));
        Assert.Equal("HeightAnnotations", CategoryOf("hgt-2"));
    }

    [Fact]
    public void MapperFallsBackToLayerNameAndEntityTypeOnlyWhenTheyAgree()
    {
        var profile = new FirmProfile { Name = "Office", LayerMappings = new(), FamilyBindings = new Dictionary<string, string>(), FallbackFamily = "F" };
        var types = new Dictionary<string, IReadOnlySet<string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["MYWALL"] = new HashSet<string> { "LINE" },
            ["MYDOOR"] = new HashSet<string> { "TEXT" },
        };
        var results = new DeterministicRuleMapper().Map(profile, ["MYWALL", "MYDOOR"], types);
        Assert.Equal("WallsInterior", results.Single(x => x.Layer == "MYWALL").Category);
        Assert.True(results.Single(x => x.Layer == "MYDOOR").IsUnmapped);
    }

    [Fact]
    public async Task LoaderRejectsInvalidRegexPattern()
    {
        await using var bad = StreamOf("""{ "name": "Office", "layerMappings": { "doors": ["re:(["] } }""");
        await Assert.ThrowsAsync<JsonException>(() => new FirmProfileLoader().LoadAsync(bad));
    }

    private static MemoryStream StreamOf(string json) => new(Encoding.UTF8.GetBytes(json));
}
#endif
