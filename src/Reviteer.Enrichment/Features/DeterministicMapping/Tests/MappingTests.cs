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

    private static CadEntity Text(string id, string layer, string text, double x = 0, double y = 0) =>
        new(id, layer, "TEXT", [new Point3(x, y, 0)], text);
    private static CadEntity Line(string id, string layer, double x1, double y1, double x2, double y2) =>
        new(id, layer, "LINE", [new Point3(x1, y1, 0), new Point3(x2, y2, 0)]);

    [Fact]
    public void ContentClassifierRecognisesHeightTextsRegardlessOfLayerName()
    {
        var entities = new[] { Text("1", "XYZ", "3.20"), Text("2", "XYZ", "2.90"), Text("3", "XYZ", "H=3.00 m"), Text("4", "XYZ", "3,10") };
        var hint = LayerContentClassifier.Classify(entities);
        Assert.Equal(LayerContentKind.HeightAnnotations, hint.Kind);
        Assert.Equal("HeightAnnotations", LayerSuggestions.Classify("XYZ", hint));
        Assert.Equal("Ignore", LayerSuggestions.Classify("A-ANNO-TEXT", LayerContentHint.None));
        Assert.Equal("HeightAnnotations", LayerSuggestions.Classify("A-ANNO-TEXT", hint));
        Assert.Equal(LayerContentKind.None, LayerContentClassifier.Classify([Text("1", "L", "150"), Text("2", "L", "99"), Text("3", "L", "12.5")]).Kind);
    }

    [Fact]
    public void ContentClassifierRecognisesRoomLabelsInsideClosedRegions()
    {
        var room = new CadEntity("r1", "ROOMS", "LWPOLYLINE", [new(0, 0, 0), new(5000, 0, 0), new(5000, 4000, 0), new(0, 4000, 0)]) { IsClosed = true };
        var labels = new[] { Text("a", "LBL", "Kitchen", 2000, 2000), Text("b", "LBL", "Bath", 1000, 1000), Text("c", "LBL", "غرفة", 3000, 3000) };
        var regions = new[] { room.Points };
        Assert.Equal(LayerContentKind.RoomLabels, LayerContentClassifier.Classify(labels, null, regions).Kind);
        Assert.Equal(LayerContentKind.None, LayerContentClassifier.Classify(labels, null, null).Kind);
    }

    [Fact]
    public void ContentClassifierRecognisesParallelPairsAtWallSpacing()
    {
        var walls = new List<CadEntity>();
        for (var i = 0; i < 3; i++)
        {
            walls.Add(Line($"a{i}", "XW", 0, i * 3000, 4000, i * 3000));
            walls.Add(Line($"b{i}", "XW", 0, i * 3000 + 200, 4000, i * 3000 + 200));
        }
        var hint = LayerContentClassifier.Classify(walls);
        Assert.Equal(LayerContentKind.Walls, hint.Kind);
        var stats = ParallelPairAnalyzer.Analyze(walls);
        Assert.Equal(200, stats.MedianSpacingMm, 1);
        var far = walls.Select((e, i) => i % 2 == 0 ? e : Line(e.Id, "XW", 0, 10_000 + i * 2000, 4000, 10_000 + i * 2000)).ToArray();
        Assert.NotEqual(LayerContentKind.Walls, LayerContentClassifier.Classify(far).Kind);
    }

    [Fact]
    public void ContentClassifierRecognisesDoorAndWindowBlocks()
    {
        var door = new CadBlock("D1", [Line("l", "0", 0, 0, 900, 0), new CadEntity("arc", "0", "ARC", [new(0, 0, 0)])], []);
        var window = new CadBlock("W1", [Line("a", "0", 0, 0, 1200, 0), Line("b", "0", 0, 100, 1200, 100), Line("c", "0", 0, 200, 1200, 200)], []);
        var blocks = new Dictionary<string, CadBlock> { ["D1"] = door, ["W1"] = window };
        CadEntity Insert(string id, string layer, string block) => new(id, layer, "INSERT", [new(0, 0, 0)], BlockName: block);
        Assert.Equal(LayerContentKind.Doors, LayerContentClassifier.Classify([Insert("1", "Q", "D1"), Insert("2", "Q", "D1")], blocks).Kind);
        Assert.Equal(LayerContentKind.Windows, LayerContentClassifier.Classify([Insert("1", "Q", "W1")], blocks).Kind);
    }

    private static MemoryStream StreamOf(string json) => new(Encoding.UTF8.GetBytes(json));
}
#endif
