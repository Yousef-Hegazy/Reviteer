using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Reviteer.Contracts;
using Reviteer.Desktop.Features.Health;
using Reviteer.Desktop.Features.RevitIpc;
using Reviteer.Desktop.Features.ScopedMcp;
using Reviteer.Desktop.Features.StandardsIpc;
using Reviteer.Enrichment.Features.ComplianceAdvisories;
using Reviteer.Enrichment.Features.DeterministicMapping;
using Reviteer.GeometryEngine.Features.MultiStoryStacking;
using Reviteer.GeometryEngine.Features.OpeningsAndJoins;
using Reviteer.GeometryEngine.Features.SingleFloorModel;
using Reviteer.GeometryEngine.Features.WallCenterlines;
using Reviteer.Ingestion.Features.FallbackChain;
using Reviteer.Standards.Features.ProfileLoader;

namespace Reviteer.Desktop.Features.ConversionPipeline;

public sealed record ConversionJobSnapshot(
    string Id,
    string Status,
    IReadOnlyList<ConversionProgress> Progress,
    ConversionResult? Result,
    string? Error,
    string? OutcomeKind = null,
    bool? OutputFileExistsOnDisk = null,
    RevitAvailabilitySnapshot? RevitAvailability = null);

public sealed class ConversionJobs(IServiceProvider services)
{
    private const int MaxRetainedTerminalJobs = 64;
    private readonly ConcurrentDictionary<string, Job> jobs = new(StringComparer.Ordinal);
    private readonly object startGate = new();
    private readonly Queue<string> terminalHistory = new();

    public string Start(ConversionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        lock (startGate)
        {
            if (jobs.Values.Any(existing => existing.Task is not { IsCompleted: true }))
            {
                throw new InvalidOperationException("CONVERSION_ALREADY_RUNNING");
            }

            var id = string.IsNullOrWhiteSpace(request.JobId) ? Guid.NewGuid().ToString("N") : request.JobId;
            var effectiveRequest = request with { JobId = id };
            var job = new Job(effectiveRequest.OutputPath);
            if (!jobs.TryAdd(id, job))
            {
                throw new InvalidOperationException("Could not start conversion.");
            }

            job.Task = Task.Run(() => RunAsync(id, job, effectiveRequest));
            return id;
        }
    }

    private async Task RunAsync(string id, Job job, ConversionRequest request)
    {
        try
        {
            job.Outcome = await services.GetRequiredService<ConversionPipelineFacade>()
                .ConvertAsync(request, new InlineProgress(job.Progress), job.Cancellation.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            job.Cancelled = true;
        }
        catch (OutputFileExistsException)
        {
            job.Error = "OUTPUT_FILE_EXISTS";
        }
        catch (CoordinationBlockedException ex)
        {
            job.Error = ex.Message;
        }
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
        catch (Exception ex) when (RevitIpcFailureClassifier.IsUnavailableFailure(ex))
        {
            job.Error = "REVIT_NOT_CONNECTED";
            var detector = services.GetService<RevitAvailabilityDetector>();
            if (detector is not null)
            {
                try { job.RevitAvailability = await detector.InspectAsync(CancellationToken.None).ConfigureAwait(false); }
                catch { /* Best-effort diagnostic snapshot. */ }
            }
        }
        catch (Exception ex) when (RevitIpcFailureClassifier.IsOutcomeUnknownFailure(ex))
        {
            job.OutcomeUnknown = true;
            job.Error = ex is TimeoutException ? "REVIT_OUTCOME_TIMEOUT" : "REVIT_OUTCOME_DISCONNECTED";
            job.OutputFileExistsOnDisk = SafeFileExists(job.OutputPath);
        }
        catch (Exception ex)
        {
            job.Error = ex.Message;
        }
        finally
        {
            job.DisposeCancellationOnce();
            TrackTerminalHistory(id);
        }
    }

    public ConversionJobSnapshot Poll(string id)
    {
        if (!jobs.TryGetValue(id, out var job))
        {
            throw new KeyNotFoundException("Conversion job not found.");
        }

        var progress = new List<ConversionProgress>();
        while (job.Progress.TryDequeue(out var item))
        {
            progress.Add(item);
        }

        var finished = job.Task?.IsCompleted == true;
        if (!finished)
        {
            return new ConversionJobSnapshot(id, "running", progress, null, null, "running");
        }

        job.DisposeCancellationOnce();
        var (status, outcomeKind) = ResolveTerminalState(job);
        return new ConversionJobSnapshot(
            id,
            status,
            progress,
            job.Outcome,
            job.Error,
            outcomeKind,
            job.OutputFileExistsOnDisk,
            job.RevitAvailability);
    }

    public void Cancel(string id)
    {
        if (!jobs.TryGetValue(id, out var job))
        {
            throw new KeyNotFoundException("Conversion job not found.");
        }

        job.CancelSafely();
    }

    private static (string Status, string OutcomeKind) ResolveTerminalState(Job job)
    {
        if (job.Cancelled)
        {
            return ("cancelled", "cancelled");
        }

        if (job.OutcomeUnknown)
        {
            return ("unknown", "unknown");
        }

        if (job.Error is not null || job.Outcome?.Build.Succeeded != true)
        {
            return ("failed", "confirmed_failure");
        }

        var outcomeKind = job.Outcome.Build.Outcome == BuildOutcome.Partial ? "partial" : "succeeded";
        return ("completed", outcomeKind);
    }

    private void TrackTerminalHistory(string id)
    {
        lock (startGate)
        {
            terminalHistory.Enqueue(id);
            while (terminalHistory.Count > MaxRetainedTerminalJobs)
            {
                var oldestId = terminalHistory.Dequeue();
                if (!string.Equals(oldestId, id, StringComparison.Ordinal))
                {
                    jobs.TryRemove(oldestId, out _);
                }
            }
        }
    }

    private static bool? SafeFileExists(string path)
    {
        try
        {
            return !string.IsNullOrWhiteSpace(path) && File.Exists(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private sealed class Job(string outputPath)
    {
        private int _cancellationDisposed;
        public string OutputPath { get; } = outputPath;
        public CancellationTokenSource Cancellation { get; } = new();
        public ConcurrentQueue<ConversionProgress> Progress { get; } = new();
        public Task? Task { get; set; }
        public ConversionResult? Outcome { get; set; }
        public string? Error { get; set; }
        public bool Cancelled { get; set; }
        public bool OutcomeUnknown { get; set; }
        public bool? OutputFileExistsOnDisk { get; set; }
        public RevitAvailabilitySnapshot? RevitAvailability { get; set; }

        public void CancelSafely()
        {
            if (Volatile.Read(ref _cancellationDisposed) != 0)
            {
                return;
            }

            try
            {
                Cancellation.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        public void DisposeCancellationOnce()
        {
            if (Interlocked.Exchange(ref _cancellationDisposed, 1) == 0)
            {
                Cancellation.Dispose();
            }
        }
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
    public override Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken) =>
        Task.FromResult(new IpcResponseEnvelope(
            request.Id,
            Ok: false,
            Error: "BUILD_APPROVAL_REQUIRED: Use conversion.build.startApproved after reviewing the current revision and output scope."));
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
        services.AddFallbackChain().AddProfileLoader().AddDeterministicMapping().AddSingleFloorModel().AddMultiStoryStacking().AddWallCenterlines().AddOpeningsAndJoins();
        services.AddSingleton<CadCoordinationService>();
        services.AddSingleton<IConversionStages, ConversionStages>();
        services.AddSingleton<OverrideStore>();
        services.AddComplianceAdvisories();
        services.AddSingleton<ConversionPipelineFacade>();
        services.AddSingleton<ConversionJobs>();
        services.AddSingleton<NativeCadPicker>();
        services.AddSingleton<ICadPicker>(sp => sp.GetRequiredService<NativeCadPicker>());
        services.AddSingleton<IOutputPicker>(sp => sp.GetRequiredService<NativeCadPicker>());
        services.AddSingleton<IPdfPicker>(sp => sp.GetRequiredService<NativeCadPicker>());
        services.AddSingleton(sp => new RevitTemplateLibrary(
            sp.GetRequiredService<TrustedPathGuard>(),
            (roots.GetValueOrDefault(PipelineFileRole.Template) ?? []).ToArray(),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Reviteer", "Templates")));
        services.AddSingleton<IIpcRequestHandler, RevitTemplatesHandler>();
        services.AddSingleton(sp => new ProfileCatalog(
            roots.GetValueOrDefault(PipelineFileRole.Profile) ?? [],
            sp.GetRequiredService<IFirmProfileLoader>(),
            sp.GetRequiredService<TrustedPathGuard>(),
            roots.GetValueOrDefault(PipelineFileRole.Template),
            sp.GetService<StandardsProfileStore>(),
            sp.GetRequiredService<RevitTemplateLibrary>()));
        services.AddSingleton<IIpcRequestHandler, BrowseCadHandler>();
        services.AddSingleton<IIpcRequestHandler, BrowseOutputHandler>();
        services.AddSingleton<IIpcRequestHandler, BrowseTemplateHandler>();
        services.AddSingleton<IIpcRequestHandler, ResolveOutputPathHandler>();
        services.AddSingleton<IIpcRequestHandler, ListProfilesHandler>();
        services.AddSingleton<IIpcRequestHandler, OpenInRevitHandler>();
        services.AddSingleton<IIpcRequestHandler, InspectCoordinationHandler>();
        services.AddSingleton<PreviewSession>();
        services.AddSingleton<IIpcRequestHandler, ValidateConversionHandler>();
        services.AddSingleton<IIpcRequestHandler, ClearPreviewHandler>();
        services.TryAddSingleton<Reviteer.Desktop.Features.ScopedMcp.McpScopeRegistry>();
        services.AddSingleton<IIpcRequestHandler, SetOutputPathHandler>();
        services.AddSingleton<IIpcRequestHandler, ResolveFreeOutputHandler>();
        services.AddSingleton<IIpcRequestHandler, GetConversionPreviewHandler>();
        services.AddSingleton<IIpcRequestHandler, GetConversionPreviewChunkHandler>();
        services.AddSingleton<IIpcRequestHandler, CancelConversionPreviewHandler>();
        services.AddSingleton<IIpcRequestHandler, PreflightDiagnosticsHandler>();
        services.AddSingleton<IIpcRequestHandler, Tier1Handler>();
        services.AddSingleton<IIpcRequestHandler, ApplyOverridesHandler>();
        services.AddSingleton<IIpcRequestHandler, IgnoreLayersHandler>();
        services.AddSingleton<IIpcRequestHandler, ExcludeElementsHandler>();
        services.AddSingleton<IIpcRequestHandler, RestoreElementsHandler>();
        services.AddSingleton<IIpcRequestHandler, SetTextDispositionHandler>();
        services.AddSingleton<IIpcRequestHandler, ResetTextDispositionHandler>();
        services.AddSingleton<IIpcRequestHandler, Tier2Handler>();
        services.AddSingleton<IIpcRequestHandler, Tier3Handler>();
        services.AddSingleton<IIpcRequestHandler, ResetOverridesHandler>();
        services.AddSingleton<IIpcRequestHandler, StartConversionHandler>();
        services.AddSingleton<IIpcRequestHandler, PollConversionHandler>();
        services.AddSingleton<IIpcRequestHandler, CancelConversionHandler>();
        return services;
    }
}
