using System.Text.Json;
using Reviteer.Contracts;
using Xunit;

namespace Reviteer.ContractGen.Tests;

public sealed class ContractTests
{
    [Fact]
    public void ModelsRoundTripDeterministically()
    {
        var model = new SemanticBuildingModel
        {
            ProjectInfo = new ProjectInfo { Name = "Villa", TrueNorthAngleDeg = 15 },
            Walls = [new WallElement("w1", "l1", new(0, 0), new(1000, 0), 200, 3400, WallRole.Exterior)],
            FloorSlabs = [new FloorSlab("s1", "l1", [new(0, 0), new(1, 0), new(1, 1)], 200, -120, true)]
        };
        AssertRoundTrip(model, ReviteerJsonContext.Default.SemanticBuildingModel);
        AssertRoundTrip(new RawCadGraph { Entities = [new CadEntity("e1", "A", "line", [new(0, 0, 0)])] }, ReviteerJsonContext.Default.RawCadGraph);
        AssertRoundTrip(new FirmProfile { LayerMappings = new() { WallsBoundary = ["BOUNDARY"] } }, ReviteerJsonContext.Default.FirmProfile);
        var json = JsonSerializer.Serialize(model, ReviteerJsonContext.Default.SemanticBuildingModel);
        Assert.Contains("\"role\":\"Exterior\"", json, StringComparison.Ordinal);
        Assert.Contains("\"isWetArea\":true", json, StringComparison.Ordinal);
    }

    [Fact]
    public void DefaultsAndEmptyCollectionsArePresent()
    {
        var defaults = new FirmProfileDefaults();
        Assert.Equal(450, defaults.GroundFloorElevationAboveStreetMm);
        Assert.Equal(1.5, defaults.RoofSlopePercent);
        Assert.Equal(12, defaults.RampMaxSlopeRatio);
        var model = new SemanticBuildingModel();
        Assert.Empty(model.Columns);
        Assert.Empty(model.Beams);
        Assert.Empty(model.Stairs);
        Assert.Empty(model.Ramps);
        Assert.Empty(model.Ceilings);
        Assert.Empty(model.Roofs);
        Assert.Empty(model.ShaftOpenings);
    }

    [Fact]
    public void GuidedIntentSnapshotRoundTripsWithTypedStateAndRevisionData()
    {
        var snapshot = new GuidedIntentSnapshot(
            Version: 1,
            IntentId: "intent-1",
            Sequence: 8,
            PreviewRevision: 4,
            State: GuidedIntentState.AwaitingAnswer,
            Reason: GuidedIntentReason.QuestionsAvailable,
            NextAction: GuidedNextAction.AnswerQuestion,
            DeliveryMode: GuidedDeliveryMode.NativeEvents,
            Questions:
            [
                new GuidedQuestionRecord(
                    new ConversionQuestion(1, "wall-height", 1, [], "Confirm height?",
                        [new("resolve", "Use 3200 mm", GuidedQuestionAction.Resolve)], "resolve", "Level height",
                        ["A-WALL"], null, "wall-height", 3),
                    "wall-height",
                    3,
                    GuidedDecisionStatus.Open,
                    null)
            ],
            UnresolvedDecisions:
            [
                new GuidedUnresolvedDecision("wall-height", "wall-height", GuidedDecisionStatus.Open,
                    GuidedIntentReason.EvidenceRequired)
            ]);

        AssertRoundTrip(snapshot, ReviteerJsonContext.Default.GuidedIntentSnapshot);
        Assert.Contains("\"state\":\"AwaitingAnswer\"", JsonSerializer.Serialize(snapshot, ReviteerJsonContext.Default.GuidedIntentSnapshot), StringComparison.Ordinal);
        Assert.Contains("\"cardRevision\":3", JsonSerializer.Serialize(snapshot, ReviteerJsonContext.Default.GuidedIntentSnapshot), StringComparison.Ordinal);
    }

    [Fact]
    public async Task GeneratedSchemaContainsEveryContractPropertyAndEnumValue()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "Reviteer.Contracts")))
        {
            root = root.Parent;
        }
        Assert.NotNull(root);
        var path = Path.Combine(root.FullName, "src", "Reviteer.Desktop.UI", "src", "shared", "contracts", "generated.ts");
        var schema = await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken);
        foreach (var type in typeof(FirmProfile).Assembly.GetExportedTypes().Where(t => !typeof(System.Text.Json.Serialization.JsonSerializerContext).IsAssignableFrom(t)))
        {
            if (type.IsEnum)
            {
                Assert.Contains($"export type {type.Name} = ", schema, StringComparison.Ordinal);
                foreach (var name in Enum.GetNames(type))
                {
                    Assert.Contains($"'{name}'", schema, StringComparison.Ordinal);
                }
                continue;
            }
            var start = schema.IndexOf($"export interface {type.Name} {{", StringComparison.Ordinal);
            Assert.True(start >= 0, $"Missing {type.Name}");
            var end = schema.IndexOf("\n}", start, StringComparison.Ordinal);
            Assert.True(end > start);
            var definition = schema[start..end];
            foreach (var property in type.GetProperties())
            {
                var name = JsonNamingPolicy.CamelCase.ConvertName(property.Name);
                Assert.Contains($"readonly {name}", definition, StringComparison.Ordinal);
            }
        }
    }

    private static void AssertRoundTrip<T>(T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> typeInfo)
    {
        var first = JsonSerializer.Serialize(value, typeInfo);
        var restored = JsonSerializer.Deserialize(first, typeInfo);
        Assert.NotNull(restored);
        Assert.Equal(first, JsonSerializer.Serialize(restored, typeInfo));
    }
}
