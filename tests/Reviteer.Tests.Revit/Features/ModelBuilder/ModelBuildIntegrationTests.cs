using System.Text.Json;
using Reviteer.Contracts;
using Reviteer.RevitBridge.Features.ExecutionHost;
using Reviteer.RevitBridge.Features.ModelBuilder;
using Reviteer.RevitBridge.Features.NamedPipeServer;
using Xunit;

namespace Reviteer.Tests.Revit.Features.ModelBuilder;

public sealed class ModelBuildIntegrationTests
{
    [Fact]
    public async Task PipeDispatchReturnsWarningsAndAllPasses()
    {
        var document = new FakeDocument();
        var handler = Handler(document);
        var request = RequestWithWall();
        var result = await handler.HandleAsync(new("1", "buildModel", JsonSerializer.Serialize(request, ReviteerJsonContext.Default.BuildRevitModelRequest)), TestContext.Current.CancellationToken);
        Assert.True(result.Ok);
        var response = JsonSerializer.Deserialize(result.PayloadJson!, ReviteerJsonContext.Default.BuildRevitModelResponse)!;
        Assert.True(response.Succeeded);
        Assert.Equal(BuildOutcome.Usable, response.Outcome);
        Assert.Equal(Enum.GetNames<ModelBuildPass>(), response.Passes.Select(x => x.PassName));
        Assert.Contains("warning", response.Warnings);
        Assert.True(document.Saved);
        Assert.False(document.LastOverwriteExisting);
    }

    [Fact]
    public async Task PartialBuildWhenSomeElementsAreSkippedReportsPartialOutcome()
    {
        var document = new FakeDocument { SkipColumns = true };
        var handler = Handler(document);
        var request = new BuildRevitModelRequest(
            new SemanticBuildingModel
            {
                Levels = [new BuildingLevel("L1", "Level 1", 0)],
                Walls = [new WallElement("W1", "L1", new Point2(0, 0), new Point2(5000, 0), 200, 3000)],
                Columns = [new ColumnElement("C1", "L1", new Point2(1000, 1000), ColumnShape.Rectangular, 300, 300, 3000, 0)]
            },
            null,
            Path.GetFullPath("output.rvt"));
        var result = await handler.HandleAsync(new("1", "buildModel", JsonSerializer.Serialize(request, ReviteerJsonContext.Default.BuildRevitModelRequest)), TestContext.Current.CancellationToken);
        var response = JsonSerializer.Deserialize(result.PayloadJson!, ReviteerJsonContext.Default.BuildRevitModelResponse)!;
        Assert.True(response.Succeeded);
        Assert.Equal(BuildOutcome.Partial, response.Outcome);
        var colPass = response.Passes.Single(p => p.PassName == "Columns");
        Assert.Equal(1, colPass.PlannedCount);
        Assert.Equal(0, colPass.CreatedCount);
        Assert.Equal(1, colPass.SkippedCount);
        Assert.True(document.Saved);
    }

    [Fact]
    public async Task ZeroMeaningfulGeometryFailsWithoutSaving()
    {
        var document = new FakeDocument { CreateCountZero = true };
        var handler = Handler(document);
        var request = RequestWithWall();
        var result = await handler.HandleAsync(new("1", "buildModel", JsonSerializer.Serialize(request, ReviteerJsonContext.Default.BuildRevitModelRequest)), TestContext.Current.CancellationToken);
        var response = JsonSerializer.Deserialize(result.PayloadJson!, ReviteerJsonContext.Default.BuildRevitModelResponse)!;
        Assert.False(response.Succeeded);
        Assert.Equal(BuildOutcome.Failed, response.Outcome);
        Assert.Null(response.OutputRvtPath);
        Assert.False(document.Saved);
        Assert.NotEmpty(response.Errors);
    }

    [Fact]
    public async Task FailedPassDoesNotSaveAndReportsError()
    {
        var document = new FakeDocument { Fail = true };
        var handler = Handler(document);
        var request = Request();
        var result = await handler.HandleAsync(new("1", "buildModel", JsonSerializer.Serialize(request, ReviteerJsonContext.Default.BuildRevitModelRequest)), TestContext.Current.CancellationToken);
        var response = JsonSerializer.Deserialize(result.PayloadJson!, ReviteerJsonContext.Default.BuildRevitModelResponse)!;
        Assert.False(response.Succeeded);
        Assert.Contains("fatal", response.Errors[0]);
        Assert.False(document.Saved);
        Assert.True(document.Disposed);
    }

    [Fact]
    public async Task RejectsInvalidRequest()
    {
        var handler = Handler(new FakeDocument());
        await Assert.ThrowsAsync<JsonException>(() => handler.HandleAsync(new("1", "buildModel", "{"), TestContext.Current.CancellationToken));
        var payload = JsonSerializer.Serialize(Request() with { OutputRvtPath = "relative.rvt" }, ReviteerJsonContext.Default.BuildRevitModelRequest);
        await Assert.ThrowsAsync<ArgumentException>(() => handler.HandleAsync(new("1", "buildModel", payload), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task DeduplicatesRepeatedBuildByJobIdAndRejectsDifferentOutputPath()
    {
        var ct = TestContext.Current.CancellationToken;
        var countingAdapter = new CountingAdapter(new FakeDocument());
        var handler = new PipeBuildModelCommandHandler(new(new InlineDispatcher(), countingAdapter, new ModelBuildJobLedger()));
        var request = RequestWithWall() with { JobId = "job-idem-1" };
        var payload = JsonSerializer.Serialize(request, ReviteerJsonContext.Default.BuildRevitModelRequest);

        var first = await handler.HandleAsync(new("1", "buildModel", payload), ct);
        var second = await handler.HandleAsync(new("2", "buildModel", payload), ct);
        Assert.True(first.Ok);
        Assert.True(second.Ok);
        Assert.Equal(1, countingAdapter.OpenCount);

        var mismatched = JsonSerializer.Serialize(request with { OutputRvtPath = Path.GetFullPath("other.rvt") }, ReviteerJsonContext.Default.BuildRevitModelRequest);
        await Assert.ThrowsAsync<ArgumentException>(() => handler.HandleAsync(new("3", "buildModel", mismatched), ct));
    }

    [Fact]
    public async Task PingReturnsProtocolVersionAndCapabilities()
    {
        var reply = await new PipePingCommandHandler().HandleAsync(new("p1", "ping"), TestContext.Current.CancellationToken);
        Assert.True(reply.Ok);
        var pong = JsonSerializer.Deserialize(reply.PayloadJson!, ReviteerJsonContext.Default.PongResponse)!;
        Assert.Equal(PipePingCommandHandler.CurrentProtocolVersion, pong.ProtocolVersion);
        Assert.NotNull(pong.Capabilities);
        Assert.Contains("buildModel", pong.Capabilities);
        Assert.Contains("openDocument", pong.Capabilities);
    }

    private sealed class CountingAdapter(FakeDocument document) : IRevitModelBuildAdapter
    {
        public int OpenCount { get; private set; }
        public IModelBuildDocument Open(IRevitExecutionContext context, BuildRevitModelRequest request)
        {
            OpenCount++;
            return document;
        }
    }

    private static BuildRevitModelRequest Request() => new(new SemanticBuildingModel(), null, Path.GetFullPath("output.rvt"));
    private static BuildRevitModelRequest RequestWithWall() => new(
        new SemanticBuildingModel
        {
            Levels = [new BuildingLevel("L1", "Level 1", 0)],
            Walls = [new WallElement("W1", "L1", new Point2(0, 0), new Point2(5000, 0), 200, 3000)]
        },
        null,
        Path.GetFullPath("output.rvt"));
    private static PipeBuildModelCommandHandler Handler(FakeDocument document) => new(new(new InlineDispatcher(), new FakeAdapter(document)));
    private sealed class FakeAdapter(FakeDocument document) : IRevitModelBuildAdapter
    {
        public IModelBuildDocument Open(IRevitExecutionContext context, BuildRevitModelRequest request) => document;
    }
    private sealed class FakeDocument : IModelBuildDocument
    {
        public bool Fail { get; init; }
        public bool CreateCountZero { get; init; }
        public bool SkipColumns { get; init; }
        public bool Saved { get; private set; }
        public bool LastOverwriteExisting { get; private set; }
        public bool Disposed { get; private set; }
        public RevitBuildPassSummary ExecutePass(PlannedModelPass pass, IDictionary<string, long> elementIds, CancellationToken cancellationToken)
        {
            var skip = CreateCountZero || (SkipColumns && pass.Pass == ModelBuildPass.Columns);
            var created = skip ? 0 : pass.Elements.Count;
            var skipped = pass.Elements.Count - created;
            return new(pass.Pass.ToString(), created, 0, pass.Pass == ModelBuildPass.Levels ? ["warning"] : [], Fail && pass.Pass == ModelBuildPass.Walls ? ["fatal"] : [], pass.Elements.Count, skipped);
        }
        public void Save(string outputPath) => Save(outputPath, overwriteExisting: false);
        public void Save(string outputPath, bool overwriteExisting)
        {
            Saved = true;
            LastOverwriteExisting = overwriteExisting;
        }
        public void Dispose() => Disposed = true;
    }
    private sealed class InlineDispatcher : IRevitCommandDispatcher
    {
        public int PendingCount => 0;
        public long TotalExecutedCount => 0;
        public long TotalFailedCount => 0;
        public int ExecutePending(IRevitExecutionContext context) => 0;
        public Task<T> EnqueueAsync<T>(string name, Func<IRevitExecutionContext, T> execute, CancellationToken cancellationToken = default)
            => Task.FromResult(execute(new RevitExecutionContext(null, new InMemoryFailureCaptureSink(), new InMemoryDialogCaptureSink(), cancellationToken)));
        public Task EnqueueAsync(string name, Action<IRevitExecutionContext> execute, CancellationToken cancellationToken = default)
            => EnqueueAsync(name, context => { execute(context); return true; }, cancellationToken);
    }
}
