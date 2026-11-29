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
    SingleFloorModelBuilder modelBuilder, IRevitIpcClient bridge) : IConversionStages
{
    public async Task<IReadOnlyList<RawCadGraph>> IngestAsync(IReadOnlyList<string> paths, CancellationToken token)
    {
        var graphs = new List<RawCadGraph>();
        foreach (var path in paths) graphs.Add(await ingestion.ImportAsync(path, cancellationToken: token).ConfigureAwait(false));
        return graphs;
    }

    public async Task<(SemanticBuildingModel Model, IReadOnlyList<string> Warnings, IReadOnlyList<PreflightDiagnostic> Preflight)> BuildModelAsync(IReadOnlyList<RawCadGraph> graphs, string profilePath, CancellationToken token)
    {
        await using var stream = new FileStream(profilePath, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous);
        var profile = await profiles.LoadAsync(stream, token).ConfigureAwait(false);
        var entities = graphs.SelectMany(graph => graph.Entities).ToArray();
        var mappings = mapper.Map(profile, graphs.SelectMany(graph => graph.Layers.Select(layer => layer.Name))
            .Concat(entities.Select(entity => entity.Layer)).Distinct(StringComparer.OrdinalIgnoreCase));
        var categories = mappings.ToDictionary(item => item.Layer, item => item.Category, StringComparer.OrdinalIgnoreCase);
        string Category(CadEntity e) => categories.GetValueOrDefault(e.Layer, "Unmapped");
        var walls = entities.Where(e => Category(e) is "WallsExterior" or "WallsInterior" or "WallsBoundary" or "CurtainWalls")
            .SelectMany(Segments).Select(s => new WallFace(s.Start, s.End)).ToArray();
        var centerlines = await wallSolver.SolveAsync(walls, cancellationToken: token).ConfigureAwait(false);
        var openingSources = entities.Where(e => e.Type == "INSERT" && e.Points.Count > 0 && Category(e) is "Doors" or "Windows").ToArray();
        var inserts = openingSources
            .Select((e, i) => new OpeningInsert($"opening-{i + 1:D6}", Category(e) == "Doors" ? OpeningKind.Door : OpeningKind.Window,
                new Point2(e.Points[0].X, e.Points[0].Y))).ToArray();
        var joined = await joins.SolveAsync(centerlines, inserts, 100, token).ConfigureAwait(false);
        var datumLevels = graphs.Skip(1).SelectMany(g => g.Entities)
            .Select(e => HeightAnnotationParser.ParseDatumElevationMm(e.Text ?? string.Empty))
            .Where(x => x.HasValue).Select(x => x!.Value).Distinct().Order().ToArray();
        var useDatums = datumLevels.Length == 2 && datumLevels[1] > datumLevels[0];
        var level = new BuildingLevel("level-1", "Level 1", useDatums ? datumLevels[0] : profile.Defaults.GroundFloorElevationAboveStreetMm);
        var top = new BuildingLevel("level-2", "Level 2", useDatums ? datumLevels[1] : level.ElevationMm + profile.Defaults.FloorToFloorGroundMm);
        var cascade = new HeightCascade();
        var storyHeight = cascade.Resolve(new(useDatums ? top.ElevationMm - level.ElevationMm : null,
            profile.Defaults.FloorToFloorGroundMm, new(level, top)));
        var wallElements = joined.Walls.Select(w => new WallElement(w.Id, level.Id, w.Start, w.End, w.ThicknessMm, storyHeight.HeightMm)
        { TopLevelId = top.Id, HeightSource = storyHeight.SourceTier }).ToArray();
        var openingElements = joined.Openings.Select(o =>
        {
            var index = Array.FindIndex(inserts, insert => insert.Id == o.Id);
            var annotations = index < 0 ? [] : openingSources[index].Attributes?.Select(a => a.Value).Prepend(openingSources[index].Text ?? string.Empty).ToArray() ?? [];
            var extracted = annotations.Select(HeightAnnotationParser.ParseOpeningHeightMm).FirstOrDefault(value => value.HasValue);
            var fallback = o.Kind == OpeningKind.Door ? profile.Defaults.DoorHeadHeightMm : profile.Defaults.WindowHeadHeightMm - profile.Defaults.WindowSillHeightMm;
            var resolved = cascade.Resolve(new(extracted, fallback, null));
            var sill = o.Kind == OpeningKind.Door ? 0 : annotations.Select(HeightAnnotationParser.ParseSillHeightMm).FirstOrDefault(value => value.HasValue) ?? profile.Defaults.WindowSillHeightMm;
            return new OpeningElement(o.Id, o.WallId, o.Kind, o.Position,
                o.Kind == OpeningKind.Door ? profile.Defaults.InteriorDoorWidthMm : 1200, resolved.HeightMm, sill)
            { HeightSource = resolved.SourceTier };
        }).ToArray();
        var combined = new RawCadGraph { Entities = entities, Blocks = graphs.SelectMany(g => g.Blocks).ToArray() };
        var model = await modelBuilder.BuildAsync(new SingleFloorInput
        {
            Level = level,
            CadGraph = combined,
            ColumnLayers = profile.LayerMappings.Columns ?? [],
            SlabEdges = entities.Where(e => Category(e) == "Slabs").SelectMany(Segments).ToArray(),
            RoomEdges = entities.Where(e => Category(e) == "Rooms").SelectMany(Segments).ToArray(),
            Walls = wallElements,
            Openings = openingElements,
            SlabThicknessMm = profile.Defaults.SlabThicknessMm,
            ColumnHeightMm = storyHeight.HeightMm
        }, token).ConfigureAwait(false);
        model = model with
        {
            Levels = [level, top],
            Columns = model.Columns.Select(column => column with { TopLevelId = top.Id, HeightSource = storyHeight.SourceTier }).ToArray()
        };
        var warnings = mappings.Where(m => m.IsUnmapped).Select(m => $"Unmapped layer: {m.Layer}")
            .Concat(joined.UnhostedOpenings.Select(o => $"Unhosted opening: {o.Id}"))
            .Concat(entities.Where(e => e.XrefPath is not null).Select(e => $"External reference requires separate import: {e.XrefPath}"))
            .Concat(entities.Where(e => e.VertexBulges?.Any(b => b != 0) == true).Select(e => $"Curved polyline skipped: {e.Id}"))
            .ToArray();
        var mappingsByLayer = mappings.ToDictionary(m => m.Layer, StringComparer.OrdinalIgnoreCase);
        var heightByOpeningId = openingElements.ToDictionary(o => o.Id, o => o.HeightSource, StringComparer.Ordinal);
        var preflightInputs = openingSources.Select((entity, index) => new PreflightElement(entity,
            mappingsByLayer[entity.Layer], HeightSource: heightByOpeningId.TryGetValue($"opening-{index + 1:D6}", out var source) ? source : null));
        var preflight = await new PreflightDiagnosticsEngine().DiagnoseAsync(preflightInputs, token).ConfigureAwait(false);
        return (model, warnings, preflight);
    }

    public async Task<BuildRevitModelResponse> BuildRevitAsync(SemanticBuildingModel model, string? templatePath, string output, CancellationToken token) =>
        await bridge.SendCommandAsync("buildModel", new BuildRevitModelRequest(model, templatePath, output),
            ReviteerJsonContext.Default.BuildRevitModelRequest, ReviteerJsonContext.Default.BuildRevitModelResponse, token).ConfigureAwait(false)
        ?? throw new InvalidDataException("RevitBridge returned an empty response.");

    private static IEnumerable<BoundarySegment> Segments(CadEntity entity)
    {
        if (entity.Type is not ("LINE" or "LWPOLYLINE" or "POLYLINE2D" or "POLYLINE3D")) yield break;
        if (entity.VertexBulges?.Any(b => b != 0) == true) yield break;
        for (var i = 1; i < entity.Points.Count; i++) yield return Segment(entity.Points[i - 1], entity.Points[i]);
        if (entity.IsClosed == true && entity.Points.Count > 2) yield return Segment(entity.Points[^1], entity.Points[0]);
    }

    private static BoundarySegment Segment(Point3 a, Point3 b) => new(new Point2(a.X, a.Y), new Point2(b.X, b.Y));
}
