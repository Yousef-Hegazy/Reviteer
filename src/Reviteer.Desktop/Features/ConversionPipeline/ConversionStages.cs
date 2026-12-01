using Reviteer.Contracts;
using Reviteer.Desktop.Features.RevitIpc;
using Reviteer.Enrichment.Features.DeterministicMapping;
using Reviteer.Enrichment.Features.HeightCascade;
using Reviteer.Enrichment.Features.PreflightDiagnostics;
using Reviteer.GeometryEngine.Features.OpeningsAndJoins;
using Reviteer.GeometryEngine.Features.SingleFloorModel;
using Reviteer.GeometryEngine.Features.WallCenterlines;
using Reviteer.Ingestion.Features.AcadSharpImport;
using Reviteer.Standards.Features.ProfileLoader;

namespace Reviteer.Desktop.Features.ConversionPipeline;

public sealed class ConversionStages(ICadIngestionProvider ingestion, IFirmProfileLoader profiles,
    IDeterministicRuleMapper mapper, WallCenterlineSolver wallSolver, OpeningsAndJoinsSolver joins,
    SingleFloorModelBuilder modelBuilder, IRevitIpcClient bridge, CadCoordinationService? coordination = null) : IConversionStages
{
    public Task<IReadOnlyList<RawCadGraph>> IngestAsync(IReadOnlyList<string> paths, CancellationToken token) =>
        IngestAsync(paths, arabicCadNormalization: true, token);

    public async Task<(IReadOnlyList<RawCadGraph> Graphs, CadCoordinationDecision Decision)> IngestCoordinatedAsync(
        ConversionRequest request,
        CancellationToken token)
    {
        if (coordination is not null)
        {
            var result = await coordination.IngestCoordinatedAsync(
                request.CadPaths,
                request.CoordinationOverrides,
                request.ArabicCadNormalization,
                request.RequireCoordinateAlignment,
                token).ConfigureAwait(false);
            return (result.Graphs, result.Decision);
        }

        var graphs = await IngestAsync(request.CadPaths, request.ArabicCadNormalization, token).ConfigureAwait(false);
        return (graphs, new CadCoordinationDecision(
            CanBuild: true,
            RequiresCoordinateAlignment: false,
            SharedOriginMm: new Point3(0, 0, 0),
            TrueNorthAngleDeg: 0,
            AlignmentStatus: CadAlignmentStatus.Resolved,
            BlockingReasons: [],
            Files: [],
            XrefDiagnostics: []));
    }

    public async Task<IReadOnlyList<RawCadGraph>> IngestAsync(IReadOnlyList<string> paths, bool arabicCadNormalization, CancellationToken token)
    {
        var graphs = new List<RawCadGraph>();
        foreach (var path in paths) graphs.Add(await ingestion.ImportAsync(path, unitlessMillimetersPerUnit: null, normalizeArabic: arabicCadNormalization, cancellationToken: token).ConfigureAwait(false));
        var duplicateIds = graphs.SelectMany(g => g.Entities).GroupBy(e => e.Id, StringComparer.Ordinal)
            .Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
        var duplicateBlocks = graphs.SelectMany(g => g.Blocks).GroupBy(b => b.Name, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (duplicateIds.Count == 0 && duplicateBlocks.Count == 0) return graphs;
        var used = graphs.SelectMany(g => g.Entities).Where(e => !duplicateIds.Contains(e.Id)).Select(e => e.Id).ToHashSet(StringComparer.Ordinal);
        return graphs.Select((graph, graphIndex) =>
        {
            var ns = $"f{graphIndex}";
            var blockRename = graph.Blocks
                .Where(b => duplicateBlocks.Contains(b.Name))
                .ToDictionary(b => b.Name, b => $"{ns}::{b.Name}", StringComparer.OrdinalIgnoreCase);
            return graph with
            {
                FileNamespace = graph.FileNamespace ?? ns,
                Entities = graph.Entities.Select((entity, entityIndex) =>
                {
                    var newId = entity.Id;
                    if (duplicateIds.Contains(entity.Id))
                    {
                        newId = $"{graphIndex}:{entityIndex}:{entity.Id}";
                        while (!used.Add(newId)) newId = "_" + newId;
                    }
                    var newBlock = entity.BlockName is not null && blockRename.TryGetValue(entity.BlockName, out var renamed)
                        ? renamed
                        : entity.BlockName;
                    return entity with { Id = newId, BlockName = newBlock, SourceFileId = entity.SourceFileId ?? ns, OriginalSourceId = entity.OriginalSourceId ?? entity.Id };
                }).ToArray(),
                Blocks = graph.Blocks.Select(block => blockRename.TryGetValue(block.Name, out var renamedBlock)
                    ? block with
                    {
                        Name = renamedBlock,
                        OriginalBlockName = block.OriginalBlockName ?? block.Name,
                        SourceFileId = block.SourceFileId ?? ns,
                        Entities = block.Entities.Select(be => be.BlockName is not null && blockRename.TryGetValue(be.BlockName, out var nested)
                            ? be with { BlockName = nested }
                            : be).ToArray()
                    }
                    : block).ToArray()
            };
        }).ToArray();
    }

    public async Task<(SemanticBuildingModel Model, IReadOnlyList<string> Warnings, IReadOnlyList<PreflightDiagnostic> Preflight)> BuildModelAsync(IReadOnlyList<RawCadGraph> graphs, string profilePath, ConversionOverrides settings, CancellationToken token)
    {
        var result = await BuildCoreAsync(graphs, profilePath, settings, token).ConfigureAwait(false);
        return (result.Model, result.Warnings, result.Preflight);
    }

    public Task<(SemanticBuildingModel Model, IReadOnlyList<string> Warnings, IReadOnlyList<PreflightDiagnostic> Preflight, IReadOnlyList<CadTextPreviewDiagnostic> TextDiagnostics)> BuildPreviewModelAsync(IReadOnlyList<RawCadGraph> graphs, string profilePath, ConversionOverrides settings, CancellationToken token) =>
        BuildCoreAsync(graphs, profilePath, settings, token);

    private async Task<(SemanticBuildingModel Model, IReadOnlyList<string> Warnings, IReadOnlyList<PreflightDiagnostic> Preflight, IReadOnlyList<CadTextPreviewDiagnostic> TextDiagnostics)> BuildCoreAsync(IReadOnlyList<RawCadGraph> graphs, string profilePath, ConversionOverrides settings, CancellationToken token)
    {
        await using var stream = new FileStream(profilePath, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous);
        var profile = await profiles.LoadAsync(stream, token).ConfigureAwait(false);
        var entities = graphs.SelectMany(graph => graph.Entities).ToArray();
        var mappings = mapper.Map(profile, graphs.SelectMany(graph => graph.Layers.Select(layer => layer.Name))
            .Concat(entities.Select(entity => entity.Layer)).Distinct(StringComparer.OrdinalIgnoreCase));
        var categories = mappings.ToDictionary(item => item.Layer, item => item.Category, StringComparer.OrdinalIgnoreCase);
        bool IsExcluded(CadEntity e) => settings.ExcludedElementIds?.Contains(e.Id) == true;
        Tier1Override? Remap(CadEntity e) =>
            settings.Tier1.LastOrDefault(x => !x.ApplyToLayer && x.ElementId == e.Id)
            ?? settings.Tier1.LastOrDefault(x => x.ApplyToLayer && string.Equals(x.CadLayer, e.Layer, StringComparison.OrdinalIgnoreCase));
        string Category(CadEntity e) => IsExcluded(e) ? "Ignore" : Remap(e)?.Category switch { "Walls" => "WallsInterior", "Floors" => "Slabs", var category when category is not null => category, _ => categories.GetValueOrDefault(e.Layer, "Unmapped") };
        var wallSources = entities.Where(e => Category(e) is "WallsExterior" or "WallsInterior" or "WallsBoundary" or "CurtainWalls")
            .SelectMany(e => Segments(e).Select(segment => (Entity: e, Segment: segment))).ToArray();
        var walls = wallSources.Select(x => new WallFace(x.Segment.Start, x.Segment.End)).ToArray();
        var centerlines = await wallSolver.SolveAsync(walls, settings.Tier2 is null ? null : new WallCenterlineOptions { MaxThicknessMm = settings.Tier2.WallPairingMaxThicknessMm, ParallelToleranceDeg = settings.Tier2.AngleSnapToleranceDeg }, token).ConfigureAwait(false);
        var openingSources = entities.Where(e => e.Type == "INSERT" && e.Points.Count > 0 && Category(e) is "Doors" or "Windows").ToArray();
        var inserts = openingSources
            .Select((e, i) => new OpeningInsert($"opening-{i + 1:D6}", Category(e) == "Doors" ? OpeningKind.Door : OpeningKind.Window,
                new Point2(e.Points[0].X, e.Points[0].Y))).ToArray();
        var joined = await joins.SolveAsync(centerlines, inserts, settings.Tier2?.GapHealingToleranceMm ?? 100, token).ConfigureAwait(false);
        var datumLevels = graphs.Skip(1).SelectMany(g => g.Entities)
            .Select(e => HeightAnnotationParser.ParseDatumElevationMm(e.Text ?? string.Empty))
            .Where(x => x.HasValue).Select(x => x!.Value).Distinct().Order().ToArray();
        var useDatums = datumLevels.Length == 2 && datumLevels[1] > datumLevels[0];
        var level = new BuildingLevel("level-1", "Level 1", useDatums ? datumLevels[0] : profile.Defaults.GroundFloorElevationAboveStreetMm);
        var top = new BuildingLevel("level-2", "Level 2", useDatums ? datumLevels[1] : level.ElevationMm + profile.Defaults.FloorToFloorGroundMm);
        var cascade = new HeightCascade();
        var storyHeight = cascade.Resolve(new(useDatums ? top.ElevationMm - level.ElevationMm : null,
            profile.Defaults.FloorToFloorGroundMm, new(level, top)));
        var wallElements = joined.Walls.Select(w =>
        {
            var midpoint = new Point2((w.Start.X + w.End.X) / 2, (w.Start.Y + w.End.Y) / 2);
            var source = wallSources.OrderBy(x => DistanceToSegment(midpoint, x.Segment)).ThenBy(x => x.Entity.Id, StringComparer.Ordinal).FirstOrDefault();
            var remap = source.Entity is null ? null : Remap(source.Entity);
            var family = remap?.Family ?? (source.Entity is null ? null : mappings.First(m => m.Layer.Equals(source.Entity.Layer, StringComparison.OrdinalIgnoreCase)).Family);
            var rule = settings.Tier3.FirstOrDefault(x => string.Equals(x.SourceWallType, family, StringComparison.OrdinalIgnoreCase));
            return new WallElement(w.Id, level.Id, w.Start, w.End, rule?.ThicknessMm ?? w.ThicknessMm, remap?.HeightMm ?? storyHeight.HeightMm)
            { TopLevelId = remap is null ? top.Id : null, HeightSource = remap is null ? storyHeight.SourceTier : HeightSourceTier.Extracted, TypeName = rule?.NewWallTypeName ?? remap?.Family, SourceTypeName = rule?.SourceWallType, SourceLayer = source.Entity?.Layer };
        }).ToArray();
        var openingElements = joined.Openings.Select(o =>
        {
            var index = Array.FindIndex(inserts, insert => insert.Id == o.Id);
            var annotations = index < 0 ? [] : openingSources[index].Attributes?.Select(a => a.Value).Prepend(openingSources[index].Text ?? string.Empty).ToArray() ?? [];
            var extracted = annotations.Select(HeightAnnotationParser.ParseOpeningHeightMm).FirstOrDefault(value => value.HasValue);
            var fallback = o.Kind == OpeningKind.Door ? profile.Defaults.DoorHeadHeightMm : profile.Defaults.WindowHeadHeightMm - profile.Defaults.WindowSillHeightMm;
            var elementOverride = index < 0 ? null : Remap(openingSources[index]);
            var resolved = cascade.Resolve(new(elementOverride?.HeightMm ?? extracted, fallback, null));
            var sill = o.Kind == OpeningKind.Door ? 0 : elementOverride?.SillMm ?? annotations.Select(HeightAnnotationParser.ParseSillHeightMm).FirstOrDefault(value => value.HasValue) ?? profile.Defaults.WindowSillHeightMm;
            return new OpeningElement(o.Id, o.WallId, o.Kind, o.Position,
                o.Kind == OpeningKind.Door ? profile.Defaults.InteriorDoorWidthMm : 1200, resolved.HeightMm, sill)
            { HeightSource = resolved.SourceTier, FamilyName = elementOverride?.Family };
        }).ToArray();
        var combinedBlocks = graphs.SelectMany(g => g.Blocks)
            .GroupBy(b => b.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToArray();
        var combined = new RawCadGraph { Entities = entities.Where(e => Category(e) == "Columns").ToArray(), Blocks = combinedBlocks };
        var model = await modelBuilder.BuildAsync(new SingleFloorInput
        {
            Level = level,
            CadGraph = combined,
            ColumnLayers = entities.Where(e => Category(e) == "Columns").Select(e => e.Layer).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            SlabEdges = entities.Where(e => Category(e) == "Slabs").SelectMany(Segments).ToArray(),
            RoomEdges = entities.Where(e => Category(e) == "Rooms").SelectMany(Segments).ToArray(),
            Walls = wallElements,
            Openings = openingElements,
            SlabThicknessMm = profile.Defaults.SlabThicknessMm,
            ColumnHeightMm = storyHeight.HeightMm
        }, token).ConfigureAwait(false);
        Tier1Override? NearestOverride(Point2 position, string category, double maxDistance) => entities
            .Where(e => Category(e) == category && e.Points.Count > 0 && Remap(e) is not null && e.Points.Min(p => Math.Pow(p.X - position.X, 2) + Math.Pow(p.Y - position.Y, 2)) <= maxDistance * maxDistance)
            .OrderBy(e => e.Points.Min(p => Math.Pow(p.X - position.X, 2) + Math.Pow(p.Y - position.Y, 2)))
            .ThenBy(e => e.Id, StringComparer.Ordinal).Select(Remap).FirstOrDefault();
        model = model with
        {
            Levels = [level, top],
            Columns = model.Columns.Select(column =>
            {
                var remap = NearestOverride(column.Position, "Columns", Math.Sqrt(column.WidthMm * column.WidthMm + column.DepthMm * column.DepthMm));
                return column with { TopLevelId = remap is null ? top.Id : null, HeightSource = remap is null ? storyHeight.SourceTier : HeightSourceTier.Extracted, HeightMm = remap?.HeightMm ?? column.HeightMm, FamilyName = remap?.Family };
            }).ToArray(),
            FloorSlabs = model.FloorSlabs.Select(slab =>
            {
                var remap = slab.Boundary.Count == 0 ? null : NearestOverride(slab.Boundary[0], "Slabs", 1);
                return slab with { FamilyName = remap?.Family };
            }).ToArray()
        };
        var textResult = CadTextExtractor.Apply(
            graphs,
            model,
            settings,
            layer =>
            {
                var layerRemap = settings.Tier1.LastOrDefault(x => x.ApplyToLayer && string.Equals(x.CadLayer, layer, StringComparison.OrdinalIgnoreCase));
                return layerRemap?.Category ?? categories.GetValueOrDefault(layer, "Unmapped");
            },
            token);
        model = textResult.Model;
        var warnings = mappings.Where(m => m.IsUnmapped && entities.Any(e => string.Equals(e.Layer, m.Layer, StringComparison.OrdinalIgnoreCase) && !IsExcluded(e) && Remap(e) is null)).Select(m => $"Unmapped layer: {m.Layer}")
            .Concat(joined.UnhostedOpenings.Select(o => $"Unhosted opening: {o.Id}"))
            .Concat(entities.Where(e => e.VertexBulges?.Any(b => b != 0) == true).Select(e => $"Curved polyline skipped: {e.Id}"))
            .Concat(textResult.Warnings)
            .ToArray();
        var mappingsByLayer = mappings.ToDictionary(m => m.Layer, StringComparer.OrdinalIgnoreCase);
        var heightByOpeningId = openingElements.ToDictionary(o => o.Id, o => o.HeightSource, StringComparer.Ordinal);
        var openingIndexById = openingSources.Select((entity, index) => (entity.Id, index)).GroupBy(x => x.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().index, StringComparer.Ordinal);
        var preflightInputs = entities.Where(entity => Category(entity) != "Ignore").Select(entity =>
        {
            var mapping = mappingsByLayer[entity.Layer];
            var remap = Remap(entity);
            if (remap is not null) mapping = mapping with { Category = Category(entity), Family = remap.Family, IsUnmapped = false, UsesFallbackFamily = false };
            var activeCategory = Category(entity);
            var isSupportedProfileCategory = activeCategory is "WallsExterior" or "WallsInterior" or "WallsBoundary" or "CurtainWalls" or "Doors" or "Windows" or "Columns" or "Slabs" or "Rooms" or "TextNotes" or "Ignore";
            var suggestedCategory = mapping.IsUnmapped
                ? LayerSuggestions.Classify(mapping.Layer)
                : activeCategory switch
                {
                    "WallsInterior" or "WallsExterior" or "WallsBoundary" or "CurtainWalls" => "Walls",
                    "Slabs" => "Floors",
                    "Doors" or "Windows" or "Columns" or "Rooms" or "TextNotes" or "Ignore" => activeCategory,
                    _ => "Review"
                };
            var found = openingIndexById.TryGetValue(entity.Id, out var index);
            return new PreflightElement(
                entity,
                mapping,
                [new SuggestedRemapping(suggestedCategory, mapping.IsUnmapped ? "" : mapping.Family)],
                IsAmbiguous: !mapping.IsUnmapped && !isSupportedProfileCategory,
                HeightSource: found && heightByOpeningId.TryGetValue($"opening-{index + 1:D6}", out var source) ? source : null);
        });
        var preflight = await new PreflightDiagnosticsEngine().DiagnoseAsync(preflightInputs, token).ConfigureAwait(false);
        return (model, warnings, preflight, textResult.Diagnostics);
    }

    public Task<(SemanticBuildingModel Model, IReadOnlyList<string> Warnings, IReadOnlyList<PreflightDiagnostic> Preflight)> BuildModelAsync(IReadOnlyList<RawCadGraph> graphs, string profilePath, CancellationToken token) => BuildModelAsync(graphs, profilePath, ConversionOverrides.Empty, token);

    public Task<BuildRevitModelResponse> BuildRevitAsync(SemanticBuildingModel model, string? templatePath, string output, ConversionOverrides settings, CancellationToken token) =>
        BuildRevitAsync(model, templatePath, output, settings, overwriteExisting: false, token);

    public async Task<BuildRevitModelResponse> BuildRevitAsync(SemanticBuildingModel model, string? templatePath, string output, ConversionOverrides settings, bool overwriteExisting, CancellationToken token) =>
        await bridge.SendCommandAsync("buildModel", new BuildRevitModelRequest(model, templatePath, output, DocumentOptions: settings.Tier2 is null ? null : new DocumentGenerationOptions(settings.Tier2.GenerateFloorPlans, settings.Tier2.GenerateElevations, settings.Tier2.GenerateSchedules, settings.Tier2.GenerateAnnotations), OverwriteExisting: overwriteExisting),
            ReviteerJsonContext.Default.BuildRevitModelRequest, ReviteerJsonContext.Default.BuildRevitModelResponse, token).ConfigureAwait(false)
        ?? throw new InvalidDataException("RevitBridge returned an empty response.");

    private static IEnumerable<BoundarySegment> Segments(CadEntity entity)
    {
        if (entity.Type is not ("LINE" or "LWPOLYLINE" or "POLYLINE2D" or "POLYLINE3D")) yield break;
        if (entity.VertexBulges?.Any(b => b != 0) == true) yield break;
        for (var i = 1; i < entity.Points.Count; i++) yield return Segment(entity.Points[i - 1], entity.Points[i]);
        if (entity.IsClosed == true && entity.Points.Count > 2) yield return Segment(entity.Points[^1], entity.Points[0]);
    }

    private static double DistanceToSegment(Point2 point, BoundarySegment segment)
    {
        var dx = segment.End.X - segment.Start.X;
        var dy = segment.End.Y - segment.Start.Y;
        var lengthSquared = dx * dx + dy * dy;
        var t = lengthSquared == 0 ? 0 : Math.Clamp(((point.X - segment.Start.X) * dx + (point.Y - segment.Start.Y) * dy) / lengthSquared, 0, 1);
        return Math.Sqrt(Math.Pow(point.X - segment.Start.X - t * dx, 2) + Math.Pow(point.Y - segment.Start.Y - t * dy, 2));
    }

    private static BoundarySegment Segment(Point3 a, Point3 b) => new(new Point2(a.X, a.Y), new Point2(b.X, b.Y));
}
