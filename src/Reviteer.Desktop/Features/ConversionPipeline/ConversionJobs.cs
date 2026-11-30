using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Reviteer.Contracts;
using Reviteer.Desktop.Features.Health;
using Reviteer.Enrichment.Features.DeterministicMapping;
using Reviteer.GeometryEngine.Features.OpeningsAndJoins;
using Reviteer.GeometryEngine.Features.SingleFloorModel;
using Reviteer.GeometryEngine.Features.WallCenterlines;
using Reviteer.Ingestion.Features.FallbackChain;
using Reviteer.Standards.Features.ProfileLoader;

namespace Reviteer.Desktop.Features.ConversionPipeline;

public sealed record ConversionJobSnapshot(string Id, string Status, IReadOnlyList<ConversionProgress> Progress, ConversionResult? Result, string? Error);

public sealed class ConversionJobs(IServiceProvider services)
{
    private readonly ConcurrentDictionary<string, Job> jobs = new(StringComparer.Ordinal);

    public string Start(ConversionRequest request)
    {
        var id = Guid.NewGuid().ToString("N");
        var job = new Job();
        if (!jobs.TryAdd(id, job)) throw new InvalidOperationException("Could not start conversion.");
        job.Task = Task.Run(() => RunAsync(job, request));
        return id;
    }

    private async Task RunAsync(Job job, ConversionRequest request)
    {
        try { job.Outcome = await services.GetRequiredService<ConversionPipelineFacade>().ConvertAsync(request, new InlineProgress(job.Progress), job.Cancellation.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) { job.Cancelled = true; }
        catch (TimeoutException ex) when (ex.Message.Contains("connecting to RevitBridge pipe", StringComparison.Ordinal)) { job.Error = "REVIT_NOT_CONNECTED"; }
        catch (InvalidOperationException ex) when (ex.Message == "NO_MAPPED_ELEMENTS")
        {
            job.Error = "NO_MAPPED_ELEMENTS";
            var session = services.GetService<PreviewSession>();
            if (session is not null)
            {
                try { await session.ValidateAsync(request, job.Cancellation.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { job.Cancelled = true; }
                catch { /* Preserve NO_MAPPED_ELEMENTS if preview refresh fails. */ }
            }
        }
        catch (Exception ex) { job.Error = ex.Message; }
    }

    public ConversionJobSnapshot Poll(string id)
    {
        if (!jobs.TryGetValue(id, out var job)) throw new KeyNotFoundException("Conversion job not found.");
        var progress = new List<ConversionProgress>();
        while (job.Progress.TryDequeue(out var item)) progress.Add(item);
        var finished = job.Task?.IsCompleted == true;
        var status = !finished ? "running" : job.Cancelled ? "cancelled" : job.Error is not null ? "failed" : job.Outcome?.Build.Succeeded == true ? "completed" : "failed";
        var snapshot = new ConversionJobSnapshot(id, status, progress, finished ? job.Outcome : null, finished ? job.Error : null);
        if (finished && jobs.TryRemove(id, out var removed)) removed.Cancellation.Dispose();
        return snapshot;
    }

    public void Cancel(string id)
    {
        if (!jobs.TryGetValue(id, out var job)) throw new KeyNotFoundException("Conversion job not found.");
        job.Cancellation.Cancel();
    }

    private sealed class Job
    {
        public CancellationTokenSource Cancellation { get; } = new();
        public ConcurrentQueue<ConversionProgress> Progress { get; } = new();
        public Task? Task { get; set; }
        public ConversionResult? Outcome { get; set; }
        public string? Error { get; set; }
        public bool Cancelled { get; set; }
    }
    private sealed class InlineProgress(ConcurrentQueue<ConversionProgress> queue) : IProgress<ConversionProgress>
    {
        public void Report(ConversionProgress value) => queue.Enqueue(value);
    }
}

public sealed record ConversionJobId(string Id);

public abstract class ConversionHandler(ConversionJobs jobs) : IIpcRequestHandler
{
    protected static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    protected ConversionJobs Jobs { get; } = jobs;
    public abstract string Method { get; }
    public abstract Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken);
    protected static T Parse<T>(IpcRequestEnvelope request) => JsonSerializer.Deserialize<T>(request.PayloadJson ?? "null", JsonOptions) ?? throw new JsonException("Payload is required.");
    protected static Task<IpcResponseEnvelope> Reply<T>(IpcRequestEnvelope request, T value) => Task.FromResult(new IpcResponseEnvelope(request.Id, true, JsonSerializer.Serialize(value, JsonOptions)));
}
public sealed class StartConversionHandler(ConversionJobs jobs) : ConversionHandler(jobs)
{
    public override string Method => "conversion.start";
    public override Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken) => Reply(request, new ConversionJobId(Jobs.Start(Parse<ConversionRequest>(request))));
}
public sealed class PollConversionHandler(ConversionJobs jobs) : ConversionHandler(jobs)
{
    public override string Method => "conversion.poll";
    public override Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken) => Reply(request, Jobs.Poll(Parse<ConversionJobId>(request).Id));
}
public sealed class CancelConversionHandler(ConversionJobs jobs) : ConversionHandler(jobs)
{
    public override string Method => "conversion.cancel";
    public override Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        Jobs.Cancel(Parse<ConversionJobId>(request).Id);
        return Reply(request, true);
    }
}

public static class ConversionPipelineRegistration
{
    // Roots must come from trusted native selection/configuration, never from an IPC request.
    public static IServiceCollection AddConversionPipeline(this IServiceCollection services, IReadOnlyDictionary<PipelineFileRole, IEnumerable<string>> roots)
    {
        services.AddSingleton(_ => new TrustedPathGuard(roots));
        services.AddFallbackChain().AddProfileLoader().AddDeterministicMapping().AddSingleFloorModel().AddWallCenterlines().AddOpeningsAndJoins();
        services.AddSingleton<IConversionStages, ConversionStages>();
        services.AddSingleton<OverrideStore>();
        services.AddSingleton<ConversionPipelineFacade>();
        services.AddSingleton<ConversionJobs>();
        services.AddSingleton<NativeCadPicker>();
        services.AddSingleton<ICadPicker>(sp => sp.GetRequiredService<NativeCadPicker>());
        services.AddSingleton(sp => new ProfileCatalog(
            roots.GetValueOrDefault(PipelineFileRole.Profile) ?? [],
            sp.GetRequiredService<IFirmProfileLoader>(),
            sp.GetRequiredService<TrustedPathGuard>(),
            roots.GetValueOrDefault(PipelineFileRole.Template)));
        services.AddSingleton<IIpcRequestHandler, BrowseCadHandler>();
        services.AddSingleton<IIpcRequestHandler, ListProfilesHandler>();
        services.AddSingleton<IIpcRequestHandler, OpenInRevitHandler>();
        services.AddSingleton<PreviewSession>();
        services.AddSingleton<IIpcRequestHandler, ValidateConversionHandler>();
        services.AddSingleton<IIpcRequestHandler, ClearPreviewHandler>();
        services.AddSingleton<IIpcRequestHandler, GetConversionPreviewHandler>();
        services.AddSingleton<IIpcRequestHandler, PreflightDiagnosticsHandler>();
        services.AddSingleton<IIpcRequestHandler, Tier1Handler>();
        services.AddSingleton<IIpcRequestHandler, ApplyOverridesHandler>();
        services.AddSingleton<IIpcRequestHandler, IgnoreLayersHandler>();
        services.AddSingleton<IIpcRequestHandler, RestoreElementsHandler>();
        services.AddSingleton<IIpcRequestHandler, Tier2Handler>();
        services.AddSingleton<IIpcRequestHandler, Tier3Handler>();
        services.AddSingleton<IIpcRequestHandler, ResetOverridesHandler>();
        services.AddSingleton<IIpcRequestHandler, StartConversionHandler>();
        services.AddSingleton<IIpcRequestHandler, PollConversionHandler>();
        services.AddSingleton<IIpcRequestHandler, CancelConversionHandler>();
        return services;
    }
}
