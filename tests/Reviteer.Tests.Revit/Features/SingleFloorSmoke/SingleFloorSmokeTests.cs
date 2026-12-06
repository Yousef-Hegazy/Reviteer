using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Reviteer.Contracts;
using Reviteer.Desktop.Features.ConversionPipeline;
using Reviteer.Desktop.Features.RevitIpc;
using Reviteer.Enrichment.Features.DeterministicMapping;
using Reviteer.GeometryEngine.Features.OpeningsAndJoins;
using Reviteer.GeometryEngine.Features.SingleFloorModel;
using Reviteer.GeometryEngine.Features.WallCenterlines;
using Reviteer.Ingestion.Features.AcadSharpImport;
using Reviteer.RevitBridge.Features.ExecutionHost;
using Reviteer.RevitBridge.Features.ModelBuilder;
using Reviteer.RevitBridge.Features.NamedPipeServer;
using Reviteer.Standards.Features.ProfileLoader;
using Xunit;

namespace Reviteer.Tests.Revit.Features.SingleFloorSmoke;

public sealed class SingleFloorSmokeTests
{
    [Fact]
    public async Task PipelineProducesDeterministicModelAndOrderedBuilderCommands()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var cad = Path.Combine(root, "floor.dxf");
            var profile = Path.Combine(root, "profile.reviteer-profile.json");
            await File.WriteAllTextAsync(cad, "fixture", TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(profile, "{}", TestContext.Current.CancellationToken);
            var guard = new TrustedPathGuard(Enum.GetValues<PipelineFileRole>().ToDictionary(x => x, _ => (IEnumerable<string>)[root]));
            var adapter = new RecordingAdapter();
            var bridge = new LoopbackBridge(new PipeBuildModelCommandHandler(new(new InlineDispatcher(), adapter)));
            var stages = new ConversionStages(new FixtureIngestion(), new FixtureProfile(), new DeterministicRuleMapper(),
                new WallCenterlineSolver(), new OpeningsAndJoinsSolver(), new SingleFloorModelBuilder(), bridge);
            var pipeline = new ConversionPipelineFacade(guard, stages);
            var request = new ConversionRequest([cad], profile, null, Path.Combine(root, "output.rvt"));

            var first = await pipeline.ConvertAsync(request, cancellationToken: TestContext.Current.CancellationToken);
            var second = await pipeline.ConvertAsync(request, cancellationToken: TestContext.Current.CancellationToken);

            Assert.True(first.Build.Succeeded);
            Assert.True(second.Build.Succeeded);
            Assert.Equal(2, adapter.Models.Count);
            Assert.Equal(adapter.Models[0], adapter.Models[1]);
            Assert.Equal(adapter.Commands[0].Select(x => x.Pass), adapter.Commands[1].Select(x => x.Pass));
            for (var i = 0; i < adapter.Commands[0].Count; i++)
                Assert.Equal(adapter.Commands[0][i].Elements, adapter.Commands[1][i].Elements);
            Assert.Equal(Enum.GetNames<ModelBuildPass>(), adapter.Commands[0].Select(x => x.Pass));
            Assert.Single(adapter.Commands[0].Single(x => x.Pass == "Floors").Elements);
            Assert.Equal(2, adapter.SaveCount);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task ConversionAppliesExtractedAndProfileHeightsAndReportsProvenance()
    {
        var profilePath = Path.GetTempFileName();
        try
        {
            var stages = new ConversionStages(new FixtureIngestion(), new FixtureProfile(), new DeterministicRuleMapper(),
                new WallCenterlineSolver(), new OpeningsAndJoinsSolver(), new SingleFloorModelBuilder(), null!);
            var plan = new RawCadGraph
            {
                Layers = [new("wall", 1), new("door", 1)],
                Entities = [
                    new("wall-a", "wall", "LINE", [new(0, 0, 0), new(5000, 0, 0)]),
                    new("wall-b", "wall", "LINE", [new(0, 200, 0), new(5000, 200, 0)]),
                    new CadEntity("door-a", "door", "INSERT", [new(1000, 100, 0)]) { Attributes = [new("SIZE", "90x210")] },
                    new("door-b", "door", "INSERT", [new(3000, 100, 0)])
                ]
            };
            var elevation = new RawCadGraph { Entities = [new("datum-a", "datum", "TEXT", [], "+0.00"), new("datum-b", "datum", "TEXT", [], "+3.80")] };
            var (model, _, diagnostics) = await stages.BuildModelAsync([plan, elevation], profilePath, TestContext.Current.CancellationToken);
            Assert.NotEmpty(model.Walls);
            Assert.All(model.Walls, wall => { Assert.Equal(3800, wall.HeightMm); Assert.Equal("level-2", wall.TopLevelId); Assert.Equal(HeightSourceTier.Extracted, wall.HeightSource); });
            Assert.Equal(2100, model.Openings[0].HeightMm);
            Assert.Equal(HeightSourceTier.Extracted, model.Openings[0].HeightSource);
            Assert.Equal(2200, model.Openings[1].HeightMm);
            Assert.Equal(HeightSourceTier.ProfileDefault, model.Openings[1].HeightSource);
            Assert.Equal(HeightSourceTier.Extracted, diagnostics.Single(x => x.ElementId == "door-a").HeightSource);
            Assert.Equal(HeightSourceTier.ProfileDefault, diagnostics.Single(x => x.ElementId == "door-b").HeightSource);
            var fallback = await stages.BuildModelAsync([plan], profilePath, TestContext.Current.CancellationToken);
            Assert.All(fallback.Model.Walls, wall => { Assert.Equal(3600, wall.HeightMm); Assert.Equal(HeightSourceTier.ProfileDefault, wall.HeightSource); });
        }
        finally { File.Delete(profilePath); }
    }

    private sealed class FixtureIngestion : ICadIngestionProvider
    {
        public Task<RawCadGraph> ImportAsync(string path, double? unitlessMillimetersPerUnit = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new RawCadGraph
            {
                Layers = [new CadLayer("slab", 1)],
                Entities =
                [new CadEntity("1", "slab", "LWPOLYLINE", [new(0, 0, 0), new(5000, 0, 0), new(5000, 5000, 0), new(0, 5000, 0)]) { IsClosed = true }]
            });
    }
    private sealed class FixtureProfile : IFirmProfileLoader
    {
        public Task<FirmProfile> LoadAsync(Stream json, CancellationToken cancellationToken = default) =>
            Task.FromResult(new FirmProfile { Name = "Smoke", LayerMappings = new FirmProfileLayerMappings { Slabs = ["slab"], WallsInterior = ["wall"], Doors = ["door"] } });
    }
    private sealed class LoopbackBridge(PipeBuildModelCommandHandler handler) : IRevitIpcClient
    {
        public Task<IpcResponseEnvelope> SendAsync(IpcRequestEnvelope request, CancellationToken cancellationToken = default) => handler.HandleAsync(request, cancellationToken);
        public Task<PongResponse> PingAsync(string? clientTimestamp = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public async Task<TResponse?> SendCommandAsync<TRequest, TResponse>(string method, TRequest payload, JsonTypeInfo<TRequest> requestTypeInfo, JsonTypeInfo<TResponse> responseTypeInfo, CancellationToken cancellationToken = default)
        {
            var response = await SendAsync(new("smoke", method, JsonSerializer.Serialize(payload, requestTypeInfo)), cancellationToken);
            return JsonSerializer.Deserialize(response.PayloadJson!, responseTypeInfo);
        }
    }
    private sealed class RecordingAdapter : IRevitModelBuildAdapter
    {
        public List<string> Models { get; } = [];
        public List<List<(string Pass, string[] Elements)>> Commands { get; } = [];
        public int SaveCount { get; private set; }
        public IModelBuildDocument Open(IRevitExecutionContext context, BuildRevitModelRequest request)
        {
            Models.Add(JsonSerializer.Serialize(request.Model, ReviteerJsonContext.Default.SemanticBuildingModel));
            var commands = new List<(string Pass, string[] Elements)>();
            Commands.Add(commands);
            return new RecordingDocument(commands, () => SaveCount++);
        }
    }
    private sealed class RecordingDocument(List<(string Pass, string[] Elements)> commands, Action save) : IModelBuildDocument
    {
        public RevitBuildPassSummary ExecutePass(PlannedModelPass pass, IDictionary<string, long> elementIds, CancellationToken cancellationToken)
        {
            commands.Add((pass.Pass.ToString(), pass.Elements.Select(x => JsonSerializer.Serialize(x, x.GetType())).ToArray()));
            return new(pass.Pass.ToString(), pass.Elements.Count, 0, [], []);
        }
        public void Save(string outputPath) => save();
        public void Dispose() { }
    }
    private sealed class InlineDispatcher : IRevitCommandDispatcher
    {
        public int PendingCount => 0;
        public long TotalExecutedCount => 0;
        public long TotalFailedCount => 0;
        public int ExecutePending(IRevitExecutionContext context) => 0;
        public Task<T> EnqueueAsync<T>(string name, Func<IRevitExecutionContext, T> execute, CancellationToken cancellationToken = default) =>
            Task.FromResult(execute(new RevitExecutionContext(null, new InMemoryFailureCaptureSink(), new InMemoryDialogCaptureSink(), cancellationToken)));
        public Task EnqueueAsync(string name, Action<IRevitExecutionContext> execute, CancellationToken cancellationToken = default) =>
            EnqueueAsync(name, context => { execute(context); return true; }, cancellationToken);
    }
}
