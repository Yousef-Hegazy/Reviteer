using System.Collections.Concurrent;
using System.Text.Json;
using Reviteer.Contracts;
using Reviteer.Desktop.Features.Health;
using Reviteer.Desktop.Features.ScopedMcp;

namespace Reviteer.Desktop.Features.ConversionPipeline;

public sealed record ClearPreviewRequest(string[]? OutputPaths = null);

public sealed class ClearPreviewHandler(PreviewSession session, OverrideStore store) : IOrderedIpcRequestHandler
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    public string Method => "conversion.clearPreview";

    public void PrepareForDispatch() => session.Invalidate();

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

public sealed record SetOutputPathRequest(string OutputPath);

/// <summary>Changes only the build output target of the validated preview; answers and revision are kept.</summary>
public sealed class SetOutputPathHandler(PreviewSession session, McpScopeRegistry registry) : IIpcRequestHandler
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    public string Method => "conversion.setOutputPath";

    public Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.Deserialize<SetOutputPathRequest>(request.PayloadJson ?? "null", Options)
            ?? throw new JsonException("Payload is required.");
        var validated = registry.ValidateOutput(payload.OutputPath);
        var previous = session.TryRetargetOutput(validated);
        if (previous is not null) registry.RetargetOutput(previous, validated);
        return Task.FromResult(new IpcResponseEnvelope(request.Id, true, previous is null ? "false" : "true"));
    }
}

public sealed record ResolveFreeOutputRequest(string OutputPath);

/// <summary>
/// Returns the output path to build to: the requested path when it is free, otherwise the next free
/// "Name (2).rvt". It is a read-only check; it never retargets the session or touches the file system.
/// </summary>
public sealed class ResolveFreeOutputHandler(McpScopeRegistry registry) : IIpcRequestHandler
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    public string Method => "conversion.resolveFreeOutput";

    public Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.Deserialize<ResolveFreeOutputRequest>(request.PayloadJson ?? "null", Options)
            ?? throw new JsonException("Payload is required.");
        var validated = registry.ValidateOutput(payload.OutputPath);
        var free = OutputPathResolver.NextFreePath(validated, registry.ValidateOutput);
        var renamed = !string.Equals(free, validated, StringComparison.OrdinalIgnoreCase);
        return Task.FromResult(new IpcResponseEnvelope(request.Id, true,
            JsonSerializer.Serialize(new { outputPath = free, renamed, originalPath = validated }, Options)));
    }
}

public sealed class ValidateConversionHandler(PreviewSession session) : IOrderedIpcRequestHandler
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    private readonly ConcurrentQueue<long> _tickets = new();
    public string Method => "conversion.validate";

    public void PrepareForDispatch() => _tickets.Enqueue(session.ReserveValidationTicket());

    public async Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        if (_tickets.TryDequeue(out var ticket) && !session.IsValidationTicketCurrent(ticket))
        {
            throw new OperationCanceledException("Preview validation was superseded.");
        }

        var input = JsonSerializer.Deserialize<ConversionRequest>(request.PayloadJson ?? "null", Options)
            ?? throw new JsonException("Payload is required.");
        var preview = await session.ValidateAsync(input, cancellationToken).ConfigureAwait(false);
        var warnings = preview.Warnings.ToList();
        if (string.IsNullOrWhiteSpace(input.TemplatePath) || !File.Exists(input.TemplatePath))
        {
            warnings.Add("No Revit template (.rte) resolved; required family categories may be missing during build.");
        }
        var coordination = preview.Coordination;
        var valid = coordination?.CanBuild ?? true;
        var errors = coordination?.BlockingReasons ?? [];
        var levelAssignments = coordination?.LevelAssignments ?? [];
        return new(request.Id, true, JsonSerializer.Serialize(new
        {
            valid,
            warnings,
            warningItems = ConversionWarningClassifier.ClassifyAll(warnings),
            errors,
            revision = session.CurrentRevision,
            fingerprint = preview.Fingerprint,
            coordination,
            levelAssignments
        }, Options));
    }
}

public sealed class GetConversionPreviewHandler(PreviewSession session) : IIpcRequestHandler
{
    public const int DefaultMaxChunkBytes = 512 * 1024;
    private const int MinChunkChars = 8 * 1024;
    private const int MaxChunkCharsLimit = 512 * 1024;

    public string Method => "conversion.getPreview";

    public async Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        var args = string.IsNullOrWhiteSpace(request.PayloadJson)
            ? null
            : JsonSerializer.Deserialize(request.PayloadJson, ReviteerJsonContext.Default.GetConversionPreviewRequest);

        var allowChunked = args?.AllowChunked == true;
        var maxChunkChars = Math.Clamp((args?.MaxChunkBytes ?? DefaultMaxChunkBytes) / 2, MinChunkChars, MaxChunkCharsLimit);

        if (!session.TryBeginPreviewRead(args?.ExpectedRevision, cancellationToken, out var preview, out var revision, out var cached, out var linkedCts))
        {
            return new IpcResponseEnvelope(request.Id, true, "null");
        }

        try
        {
            if (cached is null || (allowChunked && cached.MaxChunkChars != maxChunkChars))
            {
                var token = linkedCts?.Token ?? cancellationToken;
                var json = cached?.Json ?? await Task.Run(() =>
                {
                    var dto = ViewportPreviewBuilder.Build(revision, preview!, token);
                    token.ThrowIfCancellationRequested();
                    return JsonSerializer.Serialize(dto, ReviteerJsonContext.Default.ViewportPreviewResponse);
                }, token).ConfigureAwait(false);

                if (!session.IsGenerationCurrent(revision))
                {
                    throw new OperationCanceledException("Preview session was superseded while building viewport DTO.");
                }

                var layers = cached?.Layers ?? preview!.RawCadGraph.Layers
                    .Select(l => l.Name)
                    .Concat(preview.SemanticModel.Walls.Select(w => w.SourceLayer).Where(l => !string.IsNullOrWhiteSpace(l))!)
                    .Concat(preview.SemanticModel.Columns.Select(c => c.SourceLayer).Where(l => !string.IsNullOrWhiteSpace(l))!)
                    .Distinct(StringComparer.Ordinal)
                    .Cast<string>()
                    .ToArray();
                var levelName = cached?.LevelName ?? (preview!.SemanticModel.Levels.Count > 0 ? preview.SemanticModel.Levels[0].Name : null);
                var ranges = ComputeChunkRanges(json, maxChunkChars);
                cached = new CachedSerializedPreview(revision, json, layers, levelName, maxChunkChars, ranges);
                session.StoreCachedPreview(cached);
            }

            if (allowChunked && cached.ChunkRanges.Count > 1)
            {
                var first = cached.ChunkRanges[0];
                var chunkPayload = new ViewportPreviewChunkResponse(
                    Revision: cached.Revision,
                    ChunkIndex: 0,
                    TotalChunks: cached.ChunkRanges.Count,
                    TotalChars: cached.Json.Length,
                    ChunkData: cached.Json.Substring(first.Start, first.Length),
                    Layers: cached.Layers,
                    LevelName: cached.LevelName);
                return new IpcResponseEnvelope(
                    request.Id,
                    true,
                    JsonSerializer.Serialize(chunkPayload, ReviteerJsonContext.Default.ViewportPreviewChunkResponse));
            }

            return new IpcResponseEnvelope(request.Id, true, cached.Json);
        }
        finally
        {
            session.EndPreviewRead(linkedCts);
        }
    }

    internal static IReadOnlyList<(int Start, int Length)> ComputeChunkRanges(string json, int maxChunkChars)
    {
        if (json.Length <= maxChunkChars)
        {
            return [(0, json.Length)];
        }

        var ranges = new List<(int Start, int Length)>((json.Length + maxChunkChars - 1) / maxChunkChars);
        var offset = 0;
        while (offset < json.Length)
        {
            var len = Math.Min(maxChunkChars, json.Length - offset);
            if (offset + len < json.Length && char.IsHighSurrogate(json[offset + len - 1]))
            {
                len = Math.Max(1, len - 1);
            }
            ranges.Add((offset, len));
            offset += len;
        }
        return ranges;
    }
}

public sealed class GetConversionPreviewChunkHandler(PreviewSession session) : IIpcRequestHandler
{
    public string Method => "conversion.getPreviewChunk";

    public Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        var args = JsonSerializer.Deserialize(request.PayloadJson ?? "null", ReviteerJsonContext.Default.GetConversionPreviewChunkRequest)
            ?? throw new JsonException("Chunk request payload is required.");

        var cached = session.GetCachedPreview(args.Revision);
        if (cached is null)
        {
            return Task.FromResult(new IpcResponseEnvelope(request.Id, false, Error: "Preview revision is stale or unavailable."));
        }

        if (args.ChunkIndex < 0 || args.ChunkIndex >= cached.ChunkRanges.Count)
        {
            return Task.FromResult(new IpcResponseEnvelope(request.Id, false, Error: $"Invalid preview chunk index {args.ChunkIndex}."));
        }

        var (start, length) = cached.ChunkRanges[args.ChunkIndex];
        var chunkPayload = new ViewportPreviewChunkResponse(
            Revision: cached.Revision,
            ChunkIndex: args.ChunkIndex,
            TotalChunks: cached.ChunkRanges.Count,
            TotalChars: cached.Json.Length,
            ChunkData: cached.Json.Substring(start, length));

        return Task.FromResult(new IpcResponseEnvelope(
            request.Id,
            true,
            JsonSerializer.Serialize(chunkPayload, ReviteerJsonContext.Default.ViewportPreviewChunkResponse)));
    }
}

public sealed class CancelConversionPreviewHandler(PreviewSession session) : IIpcRequestHandler
{
    public string Method => "conversion.cancelPreview";

    public Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        var args = string.IsNullOrWhiteSpace(request.PayloadJson)
            ? null
            : JsonSerializer.Deserialize(request.PayloadJson, ReviteerJsonContext.Default.CancelConversionPreviewRequest);
        session.CancelPreviewRead(args?.Revision);
        return Task.FromResult(new IpcResponseEnvelope(request.Id, true, "true"));
    }
}
