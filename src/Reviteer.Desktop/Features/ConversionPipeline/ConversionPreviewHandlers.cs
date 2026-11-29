using System.Text.Json;
using Reviteer.Contracts;
using Reviteer.Desktop.Features.Health;
using Reviteer.Enrichment.Features.PreflightDiagnostics;

namespace Reviteer.Desktop.Features.ConversionPipeline;

public sealed class PreviewSession(ConversionPipelineFacade pipeline)
{
    private ConversionPreview? current;
    private ConversionRequest? activeRequest;
    public ConversionRequest ActiveRequest => activeRequest ?? throw new InvalidOperationException("Validate a conversion first.");
    public ConversionPreview? Current => Volatile.Read(ref current);

    public async Task<ConversionPreview> ValidateAsync(ConversionRequest request, CancellationToken token)
    {
        activeRequest = null;
        Interlocked.Exchange(ref current, null);
        var preview = await pipeline.PreviewAsync(request, token).ConfigureAwait(false);
        activeRequest = request;
        Interlocked.Exchange(ref current, preview);
        return preview;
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
        return new(request.Id, true, JsonSerializer.Serialize(new { valid = true, warnings = preview.Warnings, errors = Array.Empty<string>() }, Options));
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
