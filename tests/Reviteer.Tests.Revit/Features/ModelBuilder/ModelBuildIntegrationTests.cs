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
        var request = Request();
        var result = await handler.HandleAsync(new("1", "buildModel", JsonSerializer.Serialize(request, ReviteerJsonContext.Default.BuildRevitModelRequest)), TestContext.Current.CancellationToken);
        Assert.True(result.Ok);
        var response = JsonSerializer.Deserialize(result.PayloadJson!, ReviteerJsonContext.Default.BuildRevitModelResponse)!;
        Assert.True(response.Succeeded);
        Assert.Equal(Enum.GetNames<ModelBuildPass>(), response.Passes.Select(x => x.PassName));
        Assert.Contains("warning", response.Warnings);
        Assert.True(document.Saved);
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

    private static BuildRevitModelRequest Request() => new(new SemanticBuildingModel(), null, Path.GetFullPath("output.rvt"));
    private static PipeBuildModelCommandHandler Handler(FakeDocument document) => new(new(new InlineDispatcher(), new FakeAdapter(document)));
    private sealed class FakeAdapter(FakeDocument document) : IRevitModelBuildAdapter
    {
        public IModelBuildDocument Open(IRevitExecutionContext context, BuildRevitModelRequest request) => document;
    }
    private sealed class FakeDocument : IModelBuildDocument
    {
        public bool Fail { get; init; }
        public bool Saved { get; private set; }
        public bool Disposed { get; private set; }
        public RevitBuildPassSummary ExecutePass(PlannedModelPass pass, IDictionary<string, long> elementIds, CancellationToken cancellationToken)
            => new(pass.Pass.ToString(), 0, 0, pass.Pass == ModelBuildPass.Levels ? ["warning"] : [], Fail && pass.Pass == ModelBuildPass.Walls ? ["fatal"] : []);
        public void Save(string outputPath) => Saved = true;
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
