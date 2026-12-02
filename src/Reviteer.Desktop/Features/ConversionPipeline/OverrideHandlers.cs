using System.Text.Json;
using Reviteer.Contracts;
using Reviteer.Desktop.Features.Health;
using Reviteer.Enrichment.Features.DeterministicMapping;
using Reviteer.Enrichment.Features.PreflightDiagnostics;

namespace Reviteer.Desktop.Features.ConversionPipeline;

public sealed class PreflightDiagnosticsHandler(PreviewSession session) : IIpcRequestHandler
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    public string Method => "preflight.getDiagnostics";
    public Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        var preview = session.Current;
        if (preview is null)
        {
            return Task.FromResult(new IpcResponseEnvelope(request.Id, true, JsonSerializer.Serialize(new
            {
                readyCount = 0,
                amberCount = 0,
                redCount = 0,
                textReviewCount = 0,
                buildSummary = new
                {
                    levels = 0,
                    walls = 0,
                    doors = 0,
                    windows = 0,
                    columns = 0,
                    floors = 0,
                    roofs = 0,
                    shafts = 0,
                    stairs = 0,
                    rooms = 0,
                    textNotes = 0,
                    totalElements = 0,
                    buildableGeometryCount = 0,
                    missingCategories = LayerSuggestions.SupportedRevitCategories
                },
                excludedSummary = new
                {
                    elementCount = 0,
                    layers = Array.Empty<string>(),
                    regionCount = 0
                },
                unknownLayers = Array.Empty<object>(),
                selectedRegionId = (string?)null,
                items = Array.Empty<object>(),
                textItems = Array.Empty<object>(),
                regions = Array.Empty<object>()
            }, Options)));
        }

        var entities = preview.RawCadGraph.Entities.ToDictionary(x => x.Id, StringComparer.Ordinal);
        var items = preview.Diagnostics.Select((d, index) =>
        {
            entities.TryGetValue(d.ElementId, out var entity);
            var suggestion = d.SuggestedRemappings.Count > 0 ? d.SuggestedRemappings[0] : null;
            return new
            {
                id = $"{d.ElementId}-{index}",
                elementId = d.ElementId,
                cadLayer = entity?.Layer ?? "",
                severity = d.Severity == PreflightSeverity.Green ? "green" : "amber",
                reasonCode = d.ReasonCode,
                suggestedCategory = suggestion?.Category ?? "",
                suggestedFamily = suggestion?.Family ?? "",
                levelName = preview.SemanticModel.Levels.Count > 0 ? preview.SemanticModel.Levels[0].Name : "Level 1",
                defaultHeightMm = 3000,
                defaultSillMm = 0
            };
        }).ToArray();

        var model = preview.SemanticModel;
        var wallsCount = model.Walls.Count;
        var doorsCount = model.Openings.Count(o => o.Kind == OpeningKind.Door);
        var windowsCount = model.Openings.Count(o => o.Kind == OpeningKind.Window);
        var columnsCount = model.Columns.Count;
        var floorsCount = model.FloorSlabs.Count;
        var roofsCount = model.Roofs.Count;
        var shaftsCount = model.ShaftOpenings.Count;
        var stairsCount = model.Stairs.Count;
        var roomsCount = model.Rooms.Count;
        var textNotesCount = model.TextNotes.Count;
        var buildableGeometryCount = wallsCount + doorsCount + windowsCount + columnsCount + floorsCount + roofsCount + shaftsCount + stairsCount;
        var totalElements = buildableGeometryCount + roomsCount + textNotesCount;

        var textDiagnostics = preview.TextDiagnostics
            ?? CadTextExtractor.Apply([preview.RawCadGraph], model, ConversionOverrides.Empty, _ => "Unmapped", cancellationToken).Diagnostics;
        var defaultLevelName = model.Levels.Count > 0 ? model.Levels[0].Name : "Level 1";
        var textItems = textDiagnostics.Select(t => new
        {
            id = t.Id,
            sourceEntityId = t.SourceEntityId,
            cadLayer = t.Layer,
            sourceKind = t.SourceKind,
            text = t.Text,
            originalText = t.OriginalText,
            position = new { x = t.Position.X, y = t.Position.Y, z = t.Position.Z },
            rotationDeg = t.RotationDeg,
            heightMm = t.HeightMm,
            horizontalAlignment = t.HorizontalAlignment,
            verticalAlignment = t.VerticalAlignment,
            disposition = t.Disposition.ToString(),
            roomRole = t.RoomRole,
            blockName = t.BlockName,
            tagName = t.TagName,
            fontName = t.FontName,
            diagnosticCode = t.DiagnosticCode,
            diagnosticDetail = t.DiagnosticDetail,
            reviewFlag = t.ReviewFlag,
            reviewDetail = t.ReviewDetail,
            matchedRoomId = t.MatchedRoomId,
            matchedRoomName = t.MatchedRoomName,
            matchedRoomNumber = t.MatchedRoomNumber,
            hasEntityOverride = t.HasEntityOverride,
            levelName = t.LevelName ?? defaultLevelName
        }).ToArray();
        var textReviewCount = textDiagnostics.Count(t =>
            t.Disposition != CadTextDisposition.Ignore &&
            (!string.IsNullOrEmpty(t.ReviewFlag) || !string.IsNullOrEmpty(t.DiagnosticCode)));

        var categoryCounts = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["Walls"] = wallsCount,
            ["Doors"] = doorsCount,
            ["Windows"] = windowsCount,
            ["Columns"] = columnsCount,
            ["Floors"] = floorsCount,
            ["Roofs"] = roofsCount,
            ["Shafts"] = shaftsCount,
            ["Stairs"] = stairsCount,
            ["Rooms"] = roomsCount
        };
        var missingCategories = LayerSuggestions.SupportedRevitCategories
            .Where(category => categoryCounts.GetValueOrDefault(category) == 0)
            .ToArray();

        var activeIds = preview.Diagnostics.Select(d => d.ElementId).ToHashSet(StringComparer.Ordinal);
        var excludedEntities = preview.RawCadGraph.Entities.Where(e => !activeIds.Contains(e.Id)).ToArray();
        var activeLayers = preview.RawCadGraph.Entities
            .Where(e => activeIds.Contains(e.Id))
            .Select(e => e.Layer)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var excludedLayers = excludedEntities
            .Select(e => e.Layer)
            .Where(layer => !activeLayers.Contains(layer))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(layer => layer, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var coordRegions = preview.Coordination?.Regions ?? [];
        var detectedRegions = CadSpatialRegions.Detect(preview.RawCadGraph);
        var regions = detectedRegions.Select(region =>
        {
            var coordRegion = coordRegions.FirstOrDefault(r =>
                string.Equals(r.RegionId, region.Id, StringComparison.OrdinalIgnoreCase) &&
                Math.Abs(r.BoundsMinMm.X - region.BoundsMm.MinX) <= 1.0 &&
                Math.Abs(r.BoundsMinMm.Y - region.BoundsMm.MinY) <= 1.0)
                ?? coordRegions.FirstOrDefault(r => string.Equals(r.RegionId, region.Id, StringComparison.OrdinalIgnoreCase));
            var activeCount = region.ElementIds.Count(id => activeIds.Contains(id));
            var excludedCount = region.ElementIds.Count - activeCount;
            var status = activeCount == 0 ? "excluded" : excludedCount == 0 ? "active" : "partial";
            var isRoleExcluded = coordRegion is not null &&
                coordRegion.Role is CadRegionRole.SectionElevation or CadRegionRole.Detail or CadRegionRole.Reference;
            var exclusionKind = isRoleExcluded
                ? "role"
                : activeCount < region.ElementCount
                    ? "manual"
                    : "none";
            return new
            {
                id = region.Id,
                boundsMm = region.BoundsMm,
                elementCount = region.ElementCount,
                activeCount,
                excludedCount,
                status,
                exclusionKind,
                filePath = coordRegion?.FilePath,
                role = coordRegion?.Role.ToString(),
                roleConfidence = coordRegion?.RoleConfidence.ToString(),
                roleEvidence = coordRegion?.RoleEvidence,
                roleUncertaintyReason = coordRegion?.RoleUncertaintyReason,
                assignedLevelName = coordRegion?.AssignedLevelName,
                assignedElevationMm = coordRegion?.AssignedElevationMm,
                elementIds = region.ElementIds,
                layers = region.Layers,
                sampleText = coordRegion?.SampleText ?? region.SampleText
            };
        }).ToArray();

        var activeRegions = regions.Where(r => r.activeCount > 0).ToArray();
        var excludedRegionCount = regions.Count(r => r.activeCount == 0);
        var selectedRegionId = regions.Length > 1 && activeRegions.Length == 1 ? activeRegions[0].id : null;

        var unknownLayers = items
            .Where(x => x.severity == "amber" && x.suggestedCategory != "Ignore" && !LayerSuggestions.IsSupportedCategory(x.suggestedCategory))
            .GroupBy(x => x.cadLayer, StringComparer.OrdinalIgnoreCase)
            .Select(g => new
            {
                cadLayer = g.First().cadLayer,
                elementCount = g.Select(x => x.elementId).Distinct(StringComparer.Ordinal).Count(),
                suggestedCategory = g.First().suggestedCategory
            })
            .OrderByDescending(x => x.elementCount)
            .ThenBy(x => x.cadLayer, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return Task.FromResult(new IpcResponseEnvelope(request.Id, true, JsonSerializer.Serialize(new
        {
            readyCount = totalElements,
            amberCount = items.Count(x => x.severity == "amber" && x.suggestedCategory != "Ignore"),
            redCount = 0,
            textReviewCount,
            buildSummary = new
            {
                levels = model.Levels.Count,
                walls = wallsCount,
                doors = doorsCount,
                windows = windowsCount,
                columns = columnsCount,
                floors = floorsCount,
                roofs = roofsCount,
                shafts = shaftsCount,
                stairs = stairsCount,
                rooms = roomsCount,
                textNotes = textNotesCount,
                totalElements,
                buildableGeometryCount,
                missingCategories
            },
            excludedSummary = new
            {
                elementCount = excludedEntities.Length,
                layers = excludedLayers,
                regionCount = excludedRegionCount
            },
            unknownLayers,
            selectedRegionId,
            items,
            textItems,
            regions
        }, Options)));
    }
}

public abstract class OverrideHandler<T>(PreviewSession session, OverrideStore store) : IOrderedIpcRequestHandler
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
        var preview = await Session.ValidateIfCurrentAsync(active, generation, cancellationToken).ConfigureAwait(false);
        return new(request.Id, true, JsonSerializer.Serialize(new { ok = true, revision = Session.CurrentRevision, warnings = preview.Warnings }, Options));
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
        if (!preview.SemanticModel.Levels.Any(level => string.Equals(level.Name, value.LevelName, StringComparison.OrdinalIgnoreCase))) throw new ArgumentException("The override must use a valid level in the current preview.");
        await Store.SetTier1Async(request, value, token).ConfigureAwait(false);
        if (!Session.IsGenerationCurrent(generation))
        {
            await Store.ClearSessionOverridesAsync([request.OutputPath], false, CancellationToken.None).ConfigureAwait(false);
            throw new OperationCanceledException("Preview session was invalidated or superseded.");
        }
    }
}
public sealed class ApplyOverridesHandler(PreviewSession session, OverrideStore store) : IOrderedIpcRequestHandler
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
            if (!preview.SemanticModel.Levels.Any(level => string.Equals(level.Name, value.LevelName, StringComparison.OrdinalIgnoreCase))) throw new ArgumentException("The override must use a valid level in the current preview.");
            await store.SetTier1Async(active, value, cancellationToken).ConfigureAwait(false);
        }
        if (!session.IsGenerationCurrent(generation))
        {
            await store.ClearSessionOverridesAsync([active.OutputPath], false, CancellationToken.None).ConfigureAwait(false);
            throw new OperationCanceledException("Preview session was invalidated or superseded.");
        }
        var updated = await session.ValidateIfCurrentAsync(active, generation, cancellationToken).ConfigureAwait(false);
        return new(request.Id, true, JsonSerializer.Serialize(new { ok = true, revision = session.CurrentRevision, warnings = updated.Warnings }, Options));
    }
}
public sealed class IgnoreLayersHandler(PreviewSession session, OverrideStore store) : IOrderedIpcRequestHandler
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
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
        var updated = await session.ValidateIfCurrentAsync(active, generation, cancellationToken).ConfigureAwait(false);
        return new(request.Id, true, JsonSerializer.Serialize(new { ok = true, revision = session.CurrentRevision, warnings = updated.Warnings }, Options));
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
public sealed class ResetOverridesHandler(PreviewSession session, OverrideStore store) : IOrderedIpcRequestHandler
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    public string Method => "preflight.resetOverrides";
    public async Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        var (active, _, generation) = session.CaptureActive();
        await store.ResetAsync(active, cancellationToken).ConfigureAwait(false);
        var updated = await session.ValidateIfCurrentAsync(active, generation, cancellationToken).ConfigureAwait(false);
        return new(request.Id, true, JsonSerializer.Serialize(new { ok = true, revision = session.CurrentRevision, warnings = updated.Warnings }, Options));
    }
}

public sealed class ExcludeElementsHandler(PreviewSession session, OverrideStore store) : IOrderedIpcRequestHandler
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    public string Method => "preflight.excludeElements";
    public async Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        var elementIds = JsonSerializer.Deserialize<string[]>(request.PayloadJson ?? "null", Options)
            ?? throw new JsonException("Element IDs are required.");
        if (elementIds.Length == 0) return new(request.Id, true, "true");
        var (active, preview, generation) = session.CaptureActive();
        if (preview is null) throw new InvalidOperationException("Validate a conversion first.");
        await store.ExcludeElementsAsync(active, elementIds, cancellationToken).ConfigureAwait(false);
        var updated = await session.ValidateIfCurrentAsync(active, generation, cancellationToken).ConfigureAwait(false);
        return new(request.Id, true, JsonSerializer.Serialize(new { ok = true, revision = session.CurrentRevision, warnings = updated.Warnings }, Options));
    }
}

public sealed class RestoreElementsHandler(PreviewSession session, OverrideStore store) : IOrderedIpcRequestHandler
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    public string Method => "preflight.restoreElements";
    public async Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        var elementIds = JsonSerializer.Deserialize<string[]>(request.PayloadJson ?? "null", Options)
            ?? throw new JsonException("Element IDs are required.");
        if (elementIds.Length == 0) return new(request.Id, true, "true");
        var (active, _, generation) = session.CaptureActive();
        await store.RemoveElementOverridesAsync(active, elementIds, cancellationToken).ConfigureAwait(false);
        var updated = await session.ValidateIfCurrentAsync(active, generation, cancellationToken).ConfigureAwait(false);
        return new(request.Id, true, JsonSerializer.Serialize(new { ok = true, revision = session.CurrentRevision, warnings = updated.Warnings }, Options));
    }
}
