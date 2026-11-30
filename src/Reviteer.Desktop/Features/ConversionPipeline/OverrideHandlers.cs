using System.Text.Json;
using Reviteer.Contracts;
using Reviteer.Desktop.Features.Health;
using Reviteer.Enrichment.Features.PreflightDiagnostics;

namespace Reviteer.Desktop.Features.ConversionPipeline;

public sealed class PreflightDiagnosticsHandler(PreviewSession session) : IIpcRequestHandler
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    public string Method => "preflight.getDiagnostics";
    public Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        var preview = session.Current;
        if (preview is null) return Task.FromResult(new IpcResponseEnvelope(request.Id, true, JsonSerializer.Serialize(new { readyCount = 0, amberCount = 0, redCount = 0, items = Array.Empty<object>(), regions = Array.Empty<object>() }, Options)));
        var entities = preview.RawCadGraph.Entities.ToDictionary(x => x.Id, StringComparer.Ordinal);
        var items = preview.Diagnostics.Select((d, index) =>
        {
            entities.TryGetValue(d.ElementId, out var entity);
            var suggestion = d.SuggestedRemappings.Count > 0 ? d.SuggestedRemappings[0] : null;
            return new { id = $"{d.ElementId}-{index}", elementId = d.ElementId, cadLayer = entity?.Layer ?? "", severity = d.Severity == PreflightSeverity.Green ? "green" : "amber", reasonCode = d.ReasonCode, suggestedCategory = suggestion?.Category ?? "", suggestedFamily = suggestion?.Family ?? "", levelName = preview.SemanticModel.Levels.Count > 0 ? preview.SemanticModel.Levels[0].Name : "Level 1", defaultHeightMm = 3000, defaultSillMm = 0 };
        }).ToArray();
        var activeIds = preview.Diagnostics.Select(d => d.ElementId).ToHashSet(StringComparer.Ordinal);
        var regions = CadSpatialRegions.Detect(preview.RawCadGraph, activeIds);
        return Task.FromResult(new IpcResponseEnvelope(request.Id, true, JsonSerializer.Serialize(new { readyCount = items.Count(x => x.severity == "green"), amberCount = items.Count(x => x.severity == "amber" && x.suggestedCategory != "Ignore"), redCount = 0, items, regions }, Options)));
    }
}

public abstract class OverrideHandler<T>(PreviewSession session, OverrideStore store) : IIpcRequestHandler
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    protected PreviewSession Session { get; } = session;
    protected OverrideStore Store { get; } = store;
    public abstract string Method { get; }
    protected abstract Task SaveAsync(ConversionRequest request, T value, CancellationToken token);
    public async Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        var value = JsonSerializer.Deserialize<T>(request.PayloadJson ?? "null", Options) ?? throw new JsonException("Payload is required.");
        var (active, _, generation) = Session.CaptureActive();
        await SaveAsync(active, value, cancellationToken).ConfigureAwait(false);
        await Session.ValidateIfCurrentAsync(active, generation, cancellationToken).ConfigureAwait(false);
        return new(request.Id, true, "true");
    }
}
public sealed class Tier1Handler(PreviewSession session, OverrideStore store) : OverrideHandler<Tier1Override>(session, store)
{
    public override string Method => "preflight.applyOverride";
    protected override async Task SaveAsync(ConversionRequest request, Tier1Override value, CancellationToken token)
    {
        var (_, preview, generation) = Session.CaptureActive();
        if (preview is null) throw new InvalidOperationException("Validate a conversion first.");
        if (!preview.RawCadGraph.Entities.Any(e => e.Id == value.ElementId && string.Equals(e.Layer, value.CadLayer, StringComparison.OrdinalIgnoreCase))) throw new ArgumentException("Override element and layer do not match the preview.");
        if (!preview.SemanticModel.Levels.Any(level => string.Equals(level.Name, value.LevelName, StringComparison.OrdinalIgnoreCase)) || !string.Equals(preview.SemanticModel.Levels[0].Name, value.LevelName, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("The override must use the current floor level.");
        await Store.SetTier1Async(request, value, token).ConfigureAwait(false);
        if (!Session.IsGenerationCurrent(generation))
        {
            await Store.ClearSessionOverridesAsync([request.OutputPath], false, CancellationToken.None).ConfigureAwait(false);
            throw new OperationCanceledException("Preview session was invalidated or superseded.");
        }
    }
}
public sealed class ApplyOverridesHandler(PreviewSession session, OverrideStore store) : IIpcRequestHandler
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    public string Method => "preflight.applyOverrides";
    public async Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        var overrides = JsonSerializer.Deserialize<Tier1Override[]>(request.PayloadJson ?? "null", Options) ?? throw new JsonException("Overrides are required.");
        if (overrides.Length == 0) return new(request.Id, true, "true");
        var (active, preview, generation) = session.CaptureActive();
        if (preview is null) throw new InvalidOperationException("Validate a conversion first.");
        foreach (var value in overrides)
        {
            if (!session.IsGenerationCurrent(generation))
            {
                await store.ClearSessionOverridesAsync([active.OutputPath], false, CancellationToken.None).ConfigureAwait(false);
                throw new OperationCanceledException("Preview session was invalidated or superseded.");
            }
            if (!preview.RawCadGraph.Entities.Any(e => e.Id == value.ElementId && string.Equals(e.Layer, value.CadLayer, StringComparison.OrdinalIgnoreCase))) throw new ArgumentException("Override element and layer do not match the preview.");
            if (!preview.SemanticModel.Levels.Any(level => string.Equals(level.Name, value.LevelName, StringComparison.OrdinalIgnoreCase)) || !string.Equals(preview.SemanticModel.Levels[0].Name, value.LevelName, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("The override must use the current floor level.");
            await store.SetTier1Async(active, value, cancellationToken).ConfigureAwait(false);
        }
        if (!session.IsGenerationCurrent(generation))
        {
            await store.ClearSessionOverridesAsync([active.OutputPath], false, CancellationToken.None).ConfigureAwait(false);
            throw new OperationCanceledException("Preview session was invalidated or superseded.");
        }
        await session.ValidateIfCurrentAsync(active, generation, cancellationToken).ConfigureAwait(false);
        return new(request.Id, true, "true");
    }
}
public sealed class IgnoreLayersHandler(PreviewSession session, OverrideStore store) : IIpcRequestHandler
{
    public string Method => "preflight.ignoreLayers";
    public async Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        var layers = JsonSerializer.Deserialize<string[]>(request.PayloadJson ?? "null") ?? throw new JsonException("Layers are required.");
        if (layers.Length == 0) return new(request.Id, true, "true");
        var (active, preview, generation) = session.CaptureActive();
        if (preview is null) throw new InvalidOperationException("Validate a conversion first.");
        var selected = new HashSet<string>(layers, StringComparer.OrdinalIgnoreCase);
        var entities = preview.RawCadGraph.Entities.Where(e => selected.Contains(e.Layer)).GroupBy(e => e.Layer, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToArray();
        if (entities.Length != selected.Count) throw new ArgumentException("Unknown layer.");
        var level = preview.SemanticModel.Levels[0].Name;
        foreach (var entity in entities)
        {
            if (!session.IsGenerationCurrent(generation))
            {
                await store.ClearSessionOverridesAsync([active.OutputPath], false, CancellationToken.None).ConfigureAwait(false);
                throw new OperationCanceledException("Preview session was invalidated or superseded.");
            }
            await store.SetTier1Async(active, new(entity.Id, entity.Layer, true, "Ignore", "Ignore", level, 3000, 0), cancellationToken).ConfigureAwait(false);
        }
        if (!session.IsGenerationCurrent(generation))
        {
            await store.ClearSessionOverridesAsync([active.OutputPath], false, CancellationToken.None).ConfigureAwait(false);
            throw new OperationCanceledException("Preview session was invalidated or superseded.");
        }
        await session.ValidateIfCurrentAsync(active, generation, cancellationToken).ConfigureAwait(false);
        return new(request.Id, true, "true");
    }
}

public sealed class Tier2Handler(PreviewSession session, OverrideStore store) : OverrideHandler<Tier2Override>(session, store)
{
    public override string Method => "preflight.updateTolerances";
    protected override Task SaveAsync(ConversionRequest request, Tier2Override value, CancellationToken token) => Store.SetTier2Async(request, value, token);
}
public sealed class Tier3Handler(PreviewSession session, OverrideStore store) : OverrideHandler<Tier3Override>(session, store)
{
    public override string Method => "preflight.duplicateWallType";
    protected override Task SaveAsync(ConversionRequest request, Tier3Override value, CancellationToken token) => Store.SetTier3Async(request, value, token);
}
public sealed class ResetOverridesHandler(PreviewSession session, OverrideStore store) : IIpcRequestHandler
{
    public string Method => "preflight.resetOverrides";
    public async Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        var (active, _, generation) = session.CaptureActive();
        await store.ResetAsync(active, cancellationToken).ConfigureAwait(false);
        await session.ValidateIfCurrentAsync(active, generation, cancellationToken).ConfigureAwait(false);
        return new(request.Id, true, "true");
    }
}
