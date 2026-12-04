using Reviteer.Contracts;
using Reviteer.Enrichment.Features.DeterministicMapping;
using Reviteer.Enrichment.Features.PreflightDiagnostics;

namespace Reviteer.Desktop.Features.ConversionPipeline;

public sealed record PreflightBuildSummaryPayload(
    int Levels,
    int Walls,
    int Doors,
    int Windows,
    int Columns,
    int Floors,
    int Roofs,
    int Shafts,
    int Stairs,
    int Rooms,
    int TextNotes,
    int TotalElements,
    int BuildableGeometryCount,
    IReadOnlyList<string> MissingCategories);

public sealed record PreflightExcludedSummaryPayload(
    int ElementCount,
    IReadOnlyList<string> Layers,
    int RegionCount);

public sealed record PreflightUnknownLayerPayload(
    string CadLayer,
    int ElementCount,
    string SuggestedCategory);

public sealed record PreflightExceptionItemPayload(
    string Id,
    string ElementId,
    string CadLayer,
    string Severity,
    string ReasonCode,
    string SuggestedCategory,
    string SuggestedFamily,
    string LevelName,
    double DefaultHeightMm,
    double DefaultSillMm);

public sealed record PreflightPointPayload(double X, double Y, double Z);

public sealed record PreflightTextItemPayload(
    string Id,
    string SourceEntityId,
    string CadLayer,
    string SourceKind,
    string Text,
    string? OriginalText,
    PreflightPointPayload Position,
    double RotationDeg,
    double HeightMm,
    string HorizontalAlignment,
    string VerticalAlignment,
    string Disposition,
    string? RoomRole,
    string? BlockName,
    string? TagName,
    string? FontName,
    string? DiagnosticCode,
    string? DiagnosticDetail,
    string? ReviewFlag,
    string? ReviewDetail,
    string? MatchedRoomId,
    string? MatchedRoomName,
    string? MatchedRoomNumber,
    bool HasEntityOverride,
    string LevelName);

public sealed record PreflightRegionPayload(
    string Id,
    CadBoundsMm BoundsMm,
    int ElementCount,
    int ActiveCount,
    int ExcludedCount,
    string Status,
    string ExclusionKind,
    string? FilePath,
    string? Role,
    string? RoleConfidence,
    string? RoleEvidence,
    string? RoleUncertaintyReason,
    string? AssignedLevelName,
    double? AssignedElevationMm,
    IReadOnlyList<string> ElementIds,
    IReadOnlyList<string> Layers,
    string? SampleText);

public sealed record PreflightSnapshotPayload(
    int ReadyCount,
    int AmberCount,
    int RedCount,
    int TextReviewCount,
    PreflightBuildSummaryPayload BuildSummary,
    PreflightExcludedSummaryPayload ExcludedSummary,
    IReadOnlyList<PreflightUnknownLayerPayload> UnknownLayers,
    string? SelectedRegionId,
    IReadOnlyList<PreflightExceptionItemPayload> Items,
    IReadOnlyList<PreflightTextItemPayload> TextItems,
    IReadOnlyList<PreflightRegionPayload> Regions);

public static class PreflightSnapshotBuilder
{
    public static PreflightSnapshotPayload Empty { get; } = new(
        ReadyCount: 0,
        AmberCount: 0,
        RedCount: 0,
        TextReviewCount: 0,
        BuildSummary: new PreflightBuildSummaryPayload(
            Levels: 0,
            Walls: 0,
            Doors: 0,
            Windows: 0,
            Columns: 0,
            Floors: 0,
            Roofs: 0,
            Shafts: 0,
            Stairs: 0,
            Rooms: 0,
            TextNotes: 0,
            TotalElements: 0,
            BuildableGeometryCount: 0,
            MissingCategories: LayerSuggestions.SupportedRevitCategories),
        ExcludedSummary: new PreflightExcludedSummaryPayload(
            ElementCount: 0,
            Layers: [],
            RegionCount: 0),
        UnknownLayers: [],
        SelectedRegionId: null,
        Items: [],
        TextItems: [],
        Regions: []);

    public static PreflightSnapshotPayload Build(ConversionPreview? preview, CancellationToken cancellationToken)
    {
        if (preview is null)
        {
            return Empty;
        }

        var entities = preview.RawCadGraph.Entities.ToDictionary(x => x.Id, StringComparer.Ordinal);
        var defaultLevelName = preview.SemanticModel.Levels.Count > 0 ? preview.SemanticModel.Levels[0].Name : "Level 1";
        var items = preview.Diagnostics.Select((d, index) =>
        {
            entities.TryGetValue(d.ElementId, out var entity);
            var suggestion = d.SuggestedRemappings.Count > 0 ? d.SuggestedRemappings[0] : null;
            return new PreflightExceptionItemPayload(
                Id: $"{d.ElementId}-{index}",
                ElementId: d.ElementId,
                CadLayer: entity?.Layer ?? "",
                Severity: d.Severity == PreflightSeverity.Green ? "green" : "amber",
                ReasonCode: d.ReasonCode,
                SuggestedCategory: suggestion?.Category ?? "",
                SuggestedFamily: suggestion?.Family ?? "",
                LevelName: defaultLevelName,
                DefaultHeightMm: 3000,
                DefaultSillMm: 0);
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
        var textItems = textDiagnostics.Select(t => new PreflightTextItemPayload(
            Id: t.Id,
            SourceEntityId: t.SourceEntityId,
            CadLayer: t.Layer,
            SourceKind: t.SourceKind,
            Text: t.Text,
            OriginalText: t.OriginalText,
            Position: new PreflightPointPayload(t.Position.X, t.Position.Y, t.Position.Z),
            RotationDeg: t.RotationDeg,
            HeightMm: t.HeightMm,
            HorizontalAlignment: t.HorizontalAlignment,
            VerticalAlignment: t.VerticalAlignment,
            Disposition: t.Disposition.ToString(),
            RoomRole: t.RoomRole,
            BlockName: t.BlockName,
            TagName: t.TagName,
            FontName: t.FontName,
            DiagnosticCode: t.DiagnosticCode,
            DiagnosticDetail: t.DiagnosticDetail,
            ReviewFlag: t.ReviewFlag,
            ReviewDetail: t.ReviewDetail,
            MatchedRoomId: t.MatchedRoomId,
            MatchedRoomName: t.MatchedRoomName,
            MatchedRoomNumber: t.MatchedRoomNumber,
            HasEntityOverride: t.HasEntityOverride,
            LevelName: t.LevelName ?? defaultLevelName)).ToArray();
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
            var excludedCount = region.ElementCount - activeCount;
            var status = activeCount == 0 ? "excluded" : excludedCount == 0 ? "active" : "partial";
            var isRoleExcluded = coordRegion is not null &&
                coordRegion.Role is CadRegionRole.SectionElevation or CadRegionRole.Detail or CadRegionRole.Reference;
            var exclusionKind = isRoleExcluded
                ? "role"
                : activeCount < region.ElementCount
                    ? "manual"
                    : "none";
            return new PreflightRegionPayload(
                Id: region.Id,
                BoundsMm: region.BoundsMm,
                ElementCount: region.ElementCount,
                ActiveCount: activeCount,
                ExcludedCount: excludedCount,
                Status: status,
                ExclusionKind: exclusionKind,
                FilePath: coordRegion?.FilePath,
                Role: coordRegion?.Role.ToString(),
                RoleConfidence: coordRegion?.RoleConfidence.ToString(),
                RoleEvidence: coordRegion?.RoleEvidence,
                RoleUncertaintyReason: coordRegion?.RoleUncertaintyReason,
                AssignedLevelName: coordRegion?.AssignedLevelName,
                AssignedElevationMm: coordRegion?.AssignedElevationMm,
                ElementIds: region.ElementIds,
                Layers: region.Layers,
                SampleText: coordRegion?.SampleText ?? region.SampleText);
        }).ToArray();

        var activeRegions = regions.Where(r => r.ActiveCount > 0).ToArray();
        var excludedRegionCount = regions.Count(r => r.ActiveCount == 0);
        var selectedRegionId = regions.Length > 1 && activeRegions.Length == 1 ? activeRegions[0].Id : null;

        var unknownLayers = items
            .Where(x => x.Severity == "amber" && x.SuggestedCategory != "Ignore" && !LayerSuggestions.IsSupportedCategory(x.SuggestedCategory))
            .GroupBy(x => x.CadLayer, StringComparer.OrdinalIgnoreCase)
            .Select(g => new PreflightUnknownLayerPayload(
                CadLayer: g.First().CadLayer,
                ElementCount: g.Select(x => x.ElementId).Distinct(StringComparer.Ordinal).Count(),
                SuggestedCategory: g.First().SuggestedCategory))
            .OrderByDescending(x => x.ElementCount)
            .ThenBy(x => x.CadLayer, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return new PreflightSnapshotPayload(
            ReadyCount: totalElements,
            AmberCount: items.Count(x => x.Severity == "amber" && x.SuggestedCategory != "Ignore"),
            RedCount: 0,
            TextReviewCount: textReviewCount,
            BuildSummary: new PreflightBuildSummaryPayload(
                Levels: model.Levels.Count,
                Walls: wallsCount,
                Doors: doorsCount,
                Windows: windowsCount,
                Columns: columnsCount,
                Floors: floorsCount,
                Roofs: roofsCount,
                Shafts: shaftsCount,
                Stairs: stairsCount,
                Rooms: roomsCount,
                TextNotes: textNotesCount,
                TotalElements: totalElements,
                BuildableGeometryCount: buildableGeometryCount,
                MissingCategories: missingCategories),
            ExcludedSummary: new PreflightExcludedSummaryPayload(
                ElementCount: excludedEntities.Length,
                Layers: excludedLayers,
                RegionCount: excludedRegionCount),
            UnknownLayers: unknownLayers,
            SelectedRegionId: selectedRegionId,
            Items: items,
            TextItems: textItems,
            Regions: regions);
    }
}
