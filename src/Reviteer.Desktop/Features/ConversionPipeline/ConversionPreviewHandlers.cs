using System.Text.Json;
using Reviteer.Contracts;
using Reviteer.Desktop.Features.Health;
using Reviteer.Enrichment.Features.PreflightDiagnostics;

namespace Reviteer.Desktop.Features.ConversionPipeline;

public sealed class PreviewSession(ConversionPipelineFacade pipeline)
{
    private readonly object gate = new();
    private long generation;
    private CancellationTokenSource? activeCts;
    private ConversionPreview? current;
    private ConversionRequest? activeRequest;

    public ConversionRequest ActiveRequest
    {
        get { lock (gate) return activeRequest ?? throw new InvalidOperationException("Validate a conversion first."); }
    }

    public ConversionPreview? Current
    {
        get { lock (gate) return current; }
    }

    public (ConversionRequest Request, ConversionPreview? Preview, long Generation) CaptureActive()
    {
        lock (gate)
        {
            var request = activeRequest ?? throw new InvalidOperationException("Validate a conversion first.");
            return (request, current, generation);
        }
    }

    public bool IsGenerationCurrent(long expectedGeneration)
    {
        lock (gate) return generation == expectedGeneration;
    }

    public string? Invalidate()
    {
        CancellationTokenSource? ctsToCancel;
        string? previousOutput;
        lock (gate)
        {
            generation++;
            previousOutput = activeRequest?.OutputPath;
            activeRequest = null;
            current = null;
            ctsToCancel = activeCts;
            activeCts = null;
        }
        TryCancel(ctsToCancel);
        return previousOutput;
    }

    public Task<ConversionPreview> ValidateAsync(ConversionRequest request, CancellationToken token) =>
        ValidateCoreAsync(request, expectedGeneration: null, token);

    public Task<ConversionPreview> ValidateIfCurrentAsync(ConversionRequest request, long expectedGeneration, CancellationToken token) =>
        ValidateCoreAsync(request, expectedGeneration, token);

    private async Task<ConversionPreview> ValidateCoreAsync(ConversionRequest request, long? expectedGeneration, CancellationToken token)
    {
        using var ownCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        CancellationTokenSource? previousCts;
        long myGeneration;
        lock (gate)
        {
            if (expectedGeneration.HasValue && generation != expectedGeneration.Value)
            {
                throw new OperationCanceledException("Preview session was invalidated or superseded.");
            }
            myGeneration = ++generation;
            activeRequest = null;
            current = null;
            previousCts = activeCts;
            activeCts = ownCts;
        }
        TryCancel(previousCts);

        try
        {
            var preview = await pipeline.PreviewAsync(request, ownCts.Token).ConfigureAwait(false);
            lock (gate)
            {
                if (generation != myGeneration || ownCts.IsCancellationRequested)
                {
                    throw new OperationCanceledException("Preview validation was superseded or invalidated.");
                }
                activeRequest = request;
                current = preview;
            }
            return preview;
        }
        finally
        {
            lock (gate)
            {
                if (ReferenceEquals(activeCts, ownCts))
                {
                    activeCts = null;
                }
            }
        }
    }

    private static void TryCancel(CancellationTokenSource? cts)
    {
        if (cts is null) return;
        try { cts.Cancel(); }
        catch (ObjectDisposedException) { }
    }
}

public sealed record ClearPreviewRequest(string[]? OutputPaths = null);

public sealed class ClearPreviewHandler(PreviewSession session, OverrideStore store) : IIpcRequestHandler
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    public string Method => "conversion.clearPreview";

    public async Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        var payload = string.IsNullOrWhiteSpace(request.PayloadJson)
            ? null
            : JsonSerializer.Deserialize<ClearPreviewRequest>(request.PayloadJson, Options);
        var previousOutput = session.Invalidate();
        var targets = new List<string>();
        if (!string.IsNullOrWhiteSpace(previousOutput)) targets.Add(previousOutput);
        if (payload?.OutputPaths is not null) targets.AddRange(payload.OutputPaths);
        await store.ClearSessionOverridesAsync(targets, clearAllIfEmpty: targets.Count == 0, cancellationToken).ConfigureAwait(false);
        return new(request.Id, true, "true");
    }
}

public sealed class ValidateConversionHandler(PreviewSession session) : IIpcRequestHandler
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    public string Method => "conversion.validate";
    public async Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        var input = JsonSerializer.Deserialize<ConversionRequest>(request.PayloadJson ?? "null", Options)
            ?? throw new JsonException("Payload is required.");
        var preview = await session.ValidateAsync(input, cancellationToken).ConfigureAwait(false);
        var warnings = preview.Warnings.ToList();
        if (string.IsNullOrWhiteSpace(input.TemplatePath) || !File.Exists(input.TemplatePath))
        {
            warnings.Add("No Revit template (.rte) resolved; required family categories may be missing during build.");
        }
        return new(request.Id, true, JsonSerializer.Serialize(new { valid = true, warnings, errors = Array.Empty<string>() }, Options));
    }
}

public sealed class GetConversionPreviewHandler(PreviewSession session) : IIpcRequestHandler
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    public string Method => "conversion.getPreview";
    public Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        var preview = session.Current;
        if (preview is null) return Task.FromResult(new IpcResponseEnvelope(request.Id, true, "null"));
        var diagnostics = preview.Diagnostics.GroupBy(d => d.ElementId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Any(d => d.Severity == PreflightSeverity.Amber) ? "amber" : "green", StringComparer.Ordinal);
        return Task.FromResult(new IpcResponseEnvelope(request.Id, true, JsonSerializer.Serialize(new
        {
            preview.RawCadGraph,
            preview.SemanticModel,
            diagnostics
        }, Options)));
    }
}
