using Reviteer.Contracts;
using Reviteer.GeometryEngine.Features.SingleFloorModel;

namespace Reviteer.Desktop.Features.ConversionPipeline;

public sealed record CadTextItem(
    string Id,
    string SourceEntityId,
    string? ParentInsertId,
    string Layer,
    string SourceKind,
    string Text,
    string OriginalText,
    Point3 Position,
    double RotationDeg,
    double HeightMm,
    string HorizontalAlignment,
    string VerticalAlignment,
    string? BlockName,
    string? TagName,
    string? FontName,
    string? DiagnosticCode,
    string? DiagnosticDetail,
    string? XrefPath);

public sealed record CadTextSlicePlacement(
    RawCadGraph Graph,
    string LevelId,
    string LevelName,
    double OffsetXMm = 0,
    double OffsetYMm = 0,
    double RotationDeg = 0);

public sealed record CadTextPreviewDiagnostic(
    string Id,
    string SourceEntityId,
    string Layer,
    string SourceKind,
    string Text,
    string OriginalText,
    Point3 Position,
    double RotationDeg,
    double HeightMm,
    string HorizontalAlignment,
    string VerticalAlignment,
    CadTextDisposition Disposition,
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
    string? XrefPath,
    string? LevelId = null,
    string? LevelName = null);

public sealed record TextPipelineResult(
    SemanticBuildingModel Model,
    IReadOnlyList<CadTextPreviewDiagnostic> Diagnostics,
    IReadOnlyList<string> Warnings);

public static class CadTextExtractor
{
    public static IReadOnlyList<CadTextItem> Extract(IReadOnlyList<RawCadGraph> graphs)
    {
        ArgumentNullException.ThrowIfNull(graphs);
        var usedIds = new HashSet<string>(StringComparer.Ordinal);
        return graphs.SelectMany(g => ExtractFromGraph(g, usedIds)).ToArray();
    }

    private static List<CadTextItem> ExtractFromGraph(RawCadGraph graph, HashSet<string> usedIds)
    {
        var items = new List<CadTextItem>();

        string ReserveId(string preferred)
        {
            var id = preferred;
            var suffix = 2;
            while (!usedIds.Add(id))
            {
                id = $"{preferred}#{suffix++}";
            }
            return id;
        }

        foreach (var entity in graph.Entities)
        {
            if (entity.Type is "TEXT" or "MTEXT" or "ATTRIB")
            {
                var pt = ResolveEntityPosition(entity);
                var original = entity.OriginalText ?? entity.Text ?? string.Empty;
                var text = entity.Text ?? original;
                items.Add(new CadTextItem(
                    Id: ReserveId(entity.Id),
                    SourceEntityId: entity.Id,
                    ParentInsertId: null,
                    Layer: entity.Layer,
                    SourceKind: entity.Type,
                    Text: text,
                    OriginalText: original,
                    Position: pt,
                    RotationDeg: entity.RotationDeg ?? 0,
                    HeightMm: entity.TextHeightMm is > 0 ? entity.TextHeightMm.Value : 250,
                    HorizontalAlignment: entity.HorizontalAlignment ?? "Left",
                    VerticalAlignment: entity.VerticalAlignment ?? "Baseline",
                    BlockName: entity.BlockName,
                    TagName: null,
                    FontName: entity.FontName,
                    DiagnosticCode: entity.TextDiagnosticCode,
                    DiagnosticDetail: entity.TextDiagnosticDetail,
                    XrefPath: entity.XrefPath));
                continue;
            }

            if (entity.Type == "INSERT" && entity.Attributes is { Count: > 0 })
            {
                var fallbackPt = entity.Points.Count > 0 ? entity.Points[0] : new Point3(0, 0, 0);
                for (var i = 0; i < entity.Attributes.Count; i++)
                {
                    var attr = entity.Attributes[i];
                    var rawId = !string.IsNullOrWhiteSpace(attr.Id) ? attr.Id : $"{entity.Id}:attr:{i}";
                    var original = attr.OriginalValue ?? attr.Value;
                    items.Add(new CadTextItem(
                        Id: ReserveId(rawId),
                        SourceEntityId: entity.Id,
                        ParentInsertId: entity.Id,
                        Layer: string.IsNullOrWhiteSpace(attr.Layer) ? entity.Layer : attr.Layer,
                        SourceKind: "ATTRIB",
                        Text: attr.Value,
                        OriginalText: original,
                        Position: attr.Position ?? fallbackPt,
                        RotationDeg: attr.RotationDeg ?? entity.RotationDeg ?? 0,
                        HeightMm: attr.TextHeightMm is > 0 ? attr.TextHeightMm.Value : 250,
                        HorizontalAlignment: attr.HorizontalAlignment ?? "Left",
                        VerticalAlignment: attr.VerticalAlignment ?? "Baseline",
                        BlockName: entity.BlockName,
                        TagName: attr.Tag,
                        FontName: attr.FontName,
                        DiagnosticCode: attr.TextDiagnosticCode,
                        DiagnosticDetail: attr.TextDiagnosticDetail,
                        XrefPath: entity.XrefPath));
                }
            }
        }

        return items;
    }

    public static TextPipelineResult Apply(
        IReadOnlyList<RawCadGraph> graphs,
        SemanticBuildingModel model,
        ConversionOverrides settings,
        Func<string, string> layerCategoryResolver,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(graphs);
        ArgumentNullException.ThrowIfNull(model);
        var defaultLevelId = model.Levels.Count > 0 ? model.Levels[0].Id : "level-1";
        var defaultLevelName = model.Levels.Count > 0 ? model.Levels[0].Name : "Level 1";
        var slices = graphs.Select(g => new CadTextSlicePlacement(g, defaultLevelId, defaultLevelName)).ToArray();
        return Apply(slices, model, settings, layerCategoryResolver, cancellationToken);
    }

    public static TextPipelineResult Apply(
        IReadOnlyList<CadTextSlicePlacement> slices,
        SemanticBuildingModel model,
        ConversionOverrides settings,
        Func<string, string> layerCategoryResolver,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(slices);
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(layerCategoryResolver);

        var usedIds = new HashSet<string>(StringComparer.Ordinal);
        var slicedItems = new List<(CadTextItem Item, CadTextSlicePlacement Slice)>();
        foreach (var slice in slices)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var item in ExtractFromGraph(slice.Graph, usedIds))
            {
                slicedItems.Add((item, slice));
            }
        }

        if (slicedItems.Count == 0)
        {
            return new TextPipelineResult(model, [], []);
        }

        var defaultLevelId = model.Levels.Count > 0 ? model.Levels[0].Id : "level-1";
        var levelIdByName = model.Levels
            .GroupBy(l => l.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Id, StringComparer.OrdinalIgnoreCase);
        var levelNameById = model.Levels
            .GroupBy(l => l.Id, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().Name, StringComparer.Ordinal);

        var textOverrides = settings.TextDispositions ?? [];
        var resolvedItems = new List<(
            CadTextItem Item,
            CadTextSlicePlacement Slice,
            CadTextDisposition Disposition,
            string? RoomRole,
            string TargetLevelId,
            string TargetLevelName,
            Point2 StackedPosition,
            double StackedRotationDeg,
            bool HasEntityOverride)>(slicedItems.Count);

        foreach (var (item, slice) in slicedItems)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (disposition, roomRole, levelNameOverride, hasEntityOverride) = ResolveDisposition(item, settings, textOverrides, layerCategoryResolver);
            var targetLevelId = levelNameOverride is not null && levelIdByName.TryGetValue(levelNameOverride, out var foundLevelId)
                ? foundLevelId
                : (!string.IsNullOrWhiteSpace(slice.LevelId) ? slice.LevelId : defaultLevelId);
            var targetLevelName = levelNameById.TryGetValue(targetLevelId, out var resolvedName)
                ? resolvedName
                : (!string.IsNullOrWhiteSpace(slice.LevelName) ? slice.LevelName : "Level 1");
            var stackedPos = ApplyStackTransform(item.Position, slice);
            var stackedRot = NormalizeAngleDeg(item.RotationDeg + slice.RotationDeg);
            resolvedItems.Add((item, slice, disposition, roomRole, targetLevelId, targetLevelName, stackedPos, stackedRot, hasEntityOverride));
        }

        var roomCandidates = resolvedItems
            .Where(x => x.Disposition == CadTextDisposition.RoomLabel)
            .Select(x => new RoomLabelCandidate(
                x.Item.Id,
                x.Item.Text,
                x.Item.OriginalText,
                x.StackedPosition,
                x.Item.Layer,
                x.Item.SourceKind,
                x.Item.TagName,
                x.RoomRole,
                x.TargetLevelId))
            .ToArray();

        var matchSummary = RoomLabelMatcher.Match(model.Rooms, roomCandidates, cancellationToken);
        var roomsById = matchSummary.Rooms.ToDictionary(r => r.Id, StringComparer.Ordinal);
        var matchById = matchSummary.Results.ToDictionary(r => r.CandidateId, StringComparer.Ordinal);

        var textNotes = new List<TextNoteElement>();
        var diagnostics = new List<CadTextPreviewDiagnostic>(resolvedItems.Count);
        var warnings = new List<string>();

        foreach (var (item, _, disposition, roomRole, targetLevelId, targetLevelName, stackedPos, stackedRot, hasEntityOverride) in resolvedItems)
        {
            cancellationToken.ThrowIfCancellationRequested();
            matchById.TryGetValue(item.Id, out var match);
            RoomElement? matchedRoom = match?.MatchedRoomId is not null && roomsById.TryGetValue(match.MatchedRoomId, out var r) ? r : null;

            string? reviewFlag = null;
            string? reviewDetail = null;

            if (disposition == CadTextDisposition.RoomLabel)
            {
                if (string.IsNullOrWhiteSpace(item.Text))
                {
                    reviewFlag = RoomLabelReasonCodes.OutsideRoomBoundary;
                    reviewDetail = "Room label text is empty.";
                }
                else if (match is not null && match.Status != RoomLabelMatchStatus.Matched)
                {
                    reviewFlag = match.ReasonCode;
                    reviewDetail = match.Detail;
                }
            }

            if (disposition != CadTextDisposition.Ignore && item.DiagnosticCode is not null)
            {
                reviewFlag ??= item.DiagnosticCode;
                reviewDetail = reviewDetail is null ? item.DiagnosticDetail : $"{reviewDetail} {item.DiagnosticDetail}";
            }

            if (disposition == CadTextDisposition.ExportTextNote && !string.IsNullOrWhiteSpace(item.Text))
            {
                textNotes.Add(new TextNoteElement(
                    Id: $"textnote-{item.Id}",
                    LevelId: targetLevelId,
                    Text: item.Text,
                    Position: stackedPos,
                    RotationDeg: stackedRot,
                    HeightMm: item.HeightMm,
                    HorizontalAlignment: MapHorizontal(item.HorizontalAlignment),
                    VerticalAlignment: MapVertical(item.VerticalAlignment))
                {
                    OriginalText = item.OriginalText,
                    SourceEntityId = item.Id,
                    SourceLayer = item.Layer,
                    SourceKind = item.SourceKind,
                    FontName = item.FontName
                });
            }

            if (disposition != CadTextDisposition.Ignore && reviewFlag is not null && reviewDetail is not null)
            {
                warnings.Add($"[Text:{item.Id}] {reviewFlag}: {reviewDetail}");
            }

            // Preserve raw sheet coordinates & rotation for 2D preview diagnostics.
            diagnostics.Add(new CadTextPreviewDiagnostic(
                Id: item.Id,
                SourceEntityId: item.SourceEntityId,
                Layer: item.Layer,
                SourceKind: item.SourceKind,
                Text: item.Text,
                OriginalText: item.OriginalText,
                Position: item.Position,
                RotationDeg: item.RotationDeg,
                HeightMm: item.HeightMm,
                HorizontalAlignment: item.HorizontalAlignment,
                VerticalAlignment: item.VerticalAlignment,
                Disposition: disposition,
                RoomRole: roomRole,
                BlockName: item.BlockName,
                TagName: item.TagName,
                FontName: item.FontName,
                DiagnosticCode: item.DiagnosticCode,
                DiagnosticDetail: item.DiagnosticDetail,
                ReviewFlag: reviewFlag,
                ReviewDetail: reviewDetail,
                MatchedRoomId: matchedRoom?.Id,
                MatchedRoomName: matchedRoom?.Name,
                MatchedRoomNumber: matchedRoom?.Number,
                HasEntityOverride: hasEntityOverride,
                XrefPath: item.XrefPath,
                LevelId: targetLevelId,
                LevelName: targetLevelName));
        }

        var updatedModel = model with
        {
            Rooms = matchSummary.Rooms.ToArray(),
            TextNotes = textNotes.OrderBy(n => n.Id, StringComparer.Ordinal).ToArray()
        };

        return new TextPipelineResult(updatedModel, diagnostics, warnings);
    }

    private static Point2 ApplyStackTransform(Point3 p, CadTextSlicePlacement slice)
    {
        var rad = slice.RotationDeg * Math.PI / 180.0;
        var cos = Math.Cos(rad);
        var sin = Math.Sin(rad);
        return new Point2(
            Math.Round(cos * p.X - sin * p.Y + slice.OffsetXMm, 6),
            Math.Round(sin * p.X + cos * p.Y + slice.OffsetYMm, 6));
    }

    private static double NormalizeAngleDeg(double deg)
    {
        var normalized = deg % 360.0;
        if (normalized > 180.0) normalized -= 360.0;
        if (normalized <= -180.0) normalized += 360.0;
        return normalized == 0 ? 0 : Math.Round(normalized, 6);
    }

    private static (CadTextDisposition Disposition, string? RoomRole, string? LevelName, bool HasEntityOverride) ResolveDisposition(
        CadTextItem item,
        ConversionOverrides settings,
        IReadOnlyList<TextDispositionOverride> textOverrides,
        Func<string, string> layerCategoryResolver)
    {
        if (settings.ExcludedElementIds?.Contains(item.Id) == true)
        {
            return (CadTextDisposition.Ignore, null, null, true);
        }

        var entityTextOverride = textOverrides.LastOrDefault(x => !x.ApplyToLayer && string.Equals(x.ElementId, item.Id, StringComparison.Ordinal));
        if (entityTextOverride is not null)
        {
            return (entityTextOverride.Disposition, entityTextOverride.RoomRole, entityTextOverride.LevelName, true);
        }

        if (item.ParentInsertId is not null && settings.ExcludedElementIds?.Contains(item.ParentInsertId) == true)
        {
            return (CadTextDisposition.Ignore, null, null, false);
        }

        var entityTier1 = settings.Tier1.LastOrDefault(x => !x.ApplyToLayer && string.Equals(x.ElementId, item.Id, StringComparison.Ordinal));
        if (entityTier1 is not null)
        {
            var mapped = MapCategoryToDisposition(entityTier1.Category);
            if (mapped.HasValue) return (mapped.Value, null, null, true);
        }

        var layerTextOverride = textOverrides.LastOrDefault(x => x.ApplyToLayer && string.Equals(x.CadLayer, item.Layer, StringComparison.OrdinalIgnoreCase));
        if (layerTextOverride is not null)
        {
            return (layerTextOverride.Disposition, layerTextOverride.RoomRole, null, false);
        }

        var layerTier1 = settings.Tier1.LastOrDefault(x => x.ApplyToLayer && string.Equals(x.CadLayer, item.Layer, StringComparison.OrdinalIgnoreCase));
        if (layerTier1 is not null)
        {
            var mapped = MapCategoryToDisposition(layerTier1.Category);
            if (mapped.HasValue) return (mapped.Value, null, null, false);
        }

        var category = layerCategoryResolver(item.Layer);
        if (string.Equals(category, "Rooms", StringComparison.OrdinalIgnoreCase))
        {
            return (CadTextDisposition.RoomLabel, null, null, false);
        }

        if (string.Equals(category, "HeightAnnotations", StringComparison.OrdinalIgnoreCase))
        {
            return (CadTextDisposition.HeightAnnotation, null, null, false);
        }

        return (CadTextDisposition.ReferenceOnly, null, null, false);
    }

    private static CadTextDisposition? MapCategoryToDisposition(string category) => category switch
    {
        "Ignore" => CadTextDisposition.Ignore,
        "Rooms" => CadTextDisposition.RoomLabel,
        "TextNotes" => CadTextDisposition.ExportTextNote,
        "HeightAnnotations" => CadTextDisposition.HeightAnnotation,
        _ => null
    };

    private static Point3 ResolveEntityPosition(CadEntity entity)
    {
        if (entity.Points.Count == 0) return new Point3(0, 0, 0);
        if (entity.Points.Count >= 2 && entity.HorizontalAlignment is "Aligned" or "Fit")
        {
            var a = entity.Points[0];
            var b = entity.Points[1];
            return new Point3((a.X + b.X) / 2, (a.Y + b.Y) / 2, (a.Z + b.Z) / 2);
        }
        return entity.Points[0];
    }

    private static TextHorizontalJustification MapHorizontal(string alignment) => alignment switch
    {
        "Center" or "Middle" or "Aligned" or "Fit" => TextHorizontalJustification.Center,
        "Right" => TextHorizontalJustification.Right,
        _ => TextHorizontalJustification.Left
    };

    private static TextVerticalJustification MapVertical(string alignment) => alignment switch
    {
        "Top" => TextVerticalJustification.Top,
        "Middle" => TextVerticalJustification.Middle,
        _ => TextVerticalJustification.Bottom
    };
}
