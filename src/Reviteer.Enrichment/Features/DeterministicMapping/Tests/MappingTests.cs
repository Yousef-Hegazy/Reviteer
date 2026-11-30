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

    private static MemoryStream StreamOf(string json) => new(Encoding.UTF8.GetBytes(json));
}
#endif
