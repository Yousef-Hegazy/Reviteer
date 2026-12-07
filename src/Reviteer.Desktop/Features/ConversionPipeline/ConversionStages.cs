using Reviteer.Contracts;
using Reviteer.Desktop.Features.RevitIpc;
using Reviteer.Enrichment.Features.DeterministicMapping;
using Reviteer.Enrichment.Features.HeightCascade;
using Reviteer.Enrichment.Features.PreflightDiagnostics;
using Reviteer.GeometryEngine.Features.MultiStoryStacking;
using Reviteer.GeometryEngine.Features.OpeningsAndJoins;
using Reviteer.GeometryEngine.Features.SingleFloorModel;
using Reviteer.GeometryEngine.Features.WallCenterlines;
using Reviteer.Ingestion.Features.AcadSharpImport;
using Reviteer.Standards.Features.ProfileLoader;
using BoundarySegment = Reviteer.GeometryEngine.Features.SingleFloorModel.BoundarySegment;

namespace Reviteer.Desktop.Features.ConversionPipeline;

public sealed class ConversionStages(ICadIngestionProvider ingestion, IFirmProfileLoader profiles,
    IDeterministicRuleMapper mapper, WallCenterlineSolver wallSolver, OpeningsAndJoinsSolver joins,
    SingleFloorModelBuilder modelBuilder, IRevitIpcClient bridge, CadCoordinationService? coordination = null,
    MultiStoryStackingSolver? stackingSolver = null) : IConversionStages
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
                request.ProfilePath,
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
        var result = await BuildCoreAsync(graphs, profilePath, settings, null, null, token).ConfigureAwait(false);
        return (result.Model, result.Warnings, result.Preflight);
    }

    public async Task<(SemanticBuildingModel Model, IReadOnlyList<string> Warnings, IReadOnlyList<PreflightDiagnostic> Preflight, IReadOnlyList<LevelStackPreviewItem> LevelAssignments)> BuildModelWithCoordinationAsync(
        IReadOnlyList<RawCadGraph> graphs,
        string profilePath,
        ConversionOverrides settings,
        CadCoordinationDecision? coordinationDecision,
        IReadOnlyList<CadFileCoordinationOverride>? coordinationOverrides,
        CancellationToken token)
    {
        var result = await BuildCoreAsync(graphs, profilePath, settings, coordinationDecision, coordinationOverrides, token).ConfigureAwait(false);
        return (result.Model, result.Warnings, result.Preflight, result.LevelAssignments);
    }

    public async Task<(SemanticBuildingModel Model, IReadOnlyList<string> Warnings, IReadOnlyList<PreflightDiagnostic> Preflight, IReadOnlyList<CadTextPreviewDiagnostic> TextDiagnostics)> BuildPreviewModelAsync(IReadOnlyList<RawCadGraph> graphs, string profilePath, ConversionOverrides settings, CancellationToken token)
    {
        var result = await BuildCoreAsync(graphs, profilePath, settings, null, null, token).ConfigureAwait(false);
        return (result.Model, result.Warnings, result.Preflight, result.TextDiagnostics);
    }

    public async Task<(SemanticBuildingModel Model, IReadOnlyList<string> Warnings, IReadOnlyList<PreflightDiagnostic> Preflight, IReadOnlyList<CadTextPreviewDiagnostic> TextDiagnostics, IReadOnlyList<LevelStackPreviewItem> LevelAssignments)> BuildPreviewModelWithCoordinationAsync(
        IReadOnlyList<RawCadGraph> graphs,
        string profilePath,
        ConversionOverrides settings,
        CadCoordinationDecision? coordinationDecision,
        IReadOnlyList<CadFileCoordinationOverride>? coordinationOverrides,
        CancellationToken token)
    {
        var result = await BuildCoreAsync(graphs, profilePath, settings, coordinationDecision, coordinationOverrides, token).ConfigureAwait(false);
        return (result.Model, result.Warnings, result.Preflight, result.TextDiagnostics, result.LevelAssignments);
    }

    private async Task<(SemanticBuildingModel Model, IReadOnlyList<string> Warnings, IReadOnlyList<PreflightDiagnostic> Preflight, IReadOnlyList<CadTextPreviewDiagnostic> TextDiagnostics, IReadOnlyList<LevelStackPreviewItem> LevelAssignments)> BuildCoreAsync(
        IReadOnlyList<RawCadGraph> graphs,
        string profilePath,
        ConversionOverrides settings,
        CadCoordinationDecision? coordinationDecision,
        IReadOnlyList<CadFileCoordinationOverride>? coordinationOverrides,
        CancellationToken token)
    {
        await using var stream = new FileStream(profilePath, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous);
        var profile = await profiles.LoadAsync(stream, token).ConfigureAwait(false);
        var allEntities = graphs.SelectMany(graph => graph.Entities).ToArray();
        var entityTypesByLayer = allEntities.GroupBy(entity => entity.Layer, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => (IReadOnlySet<string>)group.Select(entity => entity.Type)
                .ToHashSet(StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);
        var mappings = mapper.Map(profile, graphs.SelectMany(graph => graph.Layers.Select(layer => layer.Name))
            .Concat(allEntities.Select(entity => entity.Layer)).Distinct(StringComparer.OrdinalIgnoreCase), entityTypesByLayer);
        var categories = mappings.ToDictionary(item => item.Layer, item => item.Category, StringComparer.OrdinalIgnoreCase);
        bool IsExcluded(CadEntity e) => settings.ExcludedElementIds?.Contains(e.Id) == true;
        var tier1ByElement = new Dictionary<string, Tier1Override>(StringComparer.Ordinal);
        var tier1ByLayer = new Dictionary<string, Tier1Override>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in settings.Tier1)
        {
            if (!item.ApplyToLayer) { if (item.ElementId is not null) tier1ByElement[item.ElementId] = item; }
            else if (item.CadLayer is not null) tier1ByLayer[item.CadLayer] = item;
        }
        var familyByLayer = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in mappings) familyByLayer.TryAdd(m.Layer, m.Family);
        var remapCache = new System.Collections.Concurrent.ConcurrentDictionary<CadEntity, Tier1Override?>(ReferenceEqualityComparer.Instance);
        var categoryCache = new System.Collections.Concurrent.ConcurrentDictionary<CadEntity, string>(ReferenceEqualityComparer.Instance);
        Tier1Override? Remap(CadEntity e) => remapCache.GetOrAdd(e, entity =>
            tier1ByElement.GetValueOrDefault(entity.Id)
            ?? (entity.Layer is not null ? tier1ByLayer.GetValueOrDefault(entity.Layer) : null));
        string Category(CadEntity e) => categoryCache.GetOrAdd(e, entity => IsExcluded(entity) ? "Ignore" : Remap(entity)?.Category switch { "Walls" => "WallsInterior", "Floors" => "Slabs", var category when category is not null => category, _ => categories.GetValueOrDefault(entity.Layer, "Unmapped") });

        var planResolution = MultiStoryPlanResolver.Resolve(graphs, coordinationDecision, coordinationOverrides, profile.Defaults);
        var combinedBlocks = graphs.SelectMany(g => g.Blocks)
            .GroupBy(b => b.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToArray();

        var cascade = new HeightCascade();
        var unhostedWarnings = new List<string>();
        var openingDiagnosticWarnings = new List<string>();
        var droppedEntityWarnings = new List<string>();
        var deviationEntityIds = new HashSet<string>(StringComparer.Ordinal);
        var heightBySourceEntityId = new Dictionary<string, HeightSourceTier>(StringComparer.Ordinal);
        var floorInputs = new List<FloorStackInput>(planResolution.PlanSlices.Count);
        var targetBasePoint = planResolution.PlanSlices.Count > 1
            ? planResolution.PlanSlices[0].BasePoint
            : null;

        for (var sliceIndex = 0; sliceIndex < planResolution.PlanSlices.Count; sliceIndex++)
        {
            var slice = planResolution.PlanSlices[sliceIndex];
            var sliceEntities = slice.Graph.Entities;
            var levelElev = slice.ElevationMm ?? 0d;
            var nextSliceElev = sliceIndex + 1 < planResolution.PlanSlices.Count ? planResolution.PlanSlices[sliceIndex + 1].ElevationMm : null;
            var groundBaseElev = planResolution.PlanSlices.FirstOrDefault(s => s.FloorRole == FloorRole.Ground)?.ElevationMm ?? levelElev;
            var nextDatumElev = nextSliceElev is null
                ? planResolution.DatumEvidence
                    .Select(d => d.IsGeometricRelative ? groundBaseElev + d.ElevationMm : d.ElevationMm)
                    .Where(e => e > levelElev + 1000)
                    .OrderBy(e => e)
                    .Cast<double?>()
                    .FirstOrDefault()
                : null;
            var nextElev = nextSliceElev is { } ne && ne > levelElev
                ? ne
                : nextDatumElev is { } nd && nd > levelElev
                    ? nd
                    : levelElev + (slice.FloorRole == FloorRole.Ground ? profile.Defaults.FloorToFloorGroundMm : profile.Defaults.FloorToFloorTypicalMm);
            var level = new BuildingLevel(slice.LevelId, slice.LevelName, levelElev);
            var top = new BuildingLevel($"{slice.LevelId}-top", $"{slice.LevelName} Top", nextElev);
            var hasDatumTop = (nextSliceElev is { } nse && nse > levelElev && planResolution.PlanSlices[sliceIndex + 1].DatumSource == HeightSourceTier.Extracted)
                || (nextDatumElev is { } nde && nde > levelElev);
            var annotatedHeightMm = hasDatumTop ? null : AnnotatedStoryHeightMm(sliceEntities, settings, Category, IsExcluded);
            var storyHeight = cascade.Resolve(new(
                hasDatumTop ? nextElev - levelElev : annotatedHeightMm,
                slice.FloorRole == FloorRole.Ground ? profile.Defaults.FloorToFloorGroundMm : profile.Defaults.FloorToFloorTypicalMm,
                new(level, top)));

            var wallSources = sliceEntities.Where(e => Category(e) is "WallsExterior" or "WallsInterior" or "WallsBoundary" or "CurtainWalls")
                .SelectMany(e => Segments(e).Select(segment => (Entity: e, Segment: segment))).ToArray();
            var walls = wallSources.Select(x => new WallFace(x.Segment.Start, x.Segment.End)).ToArray();
            var centerlines = await wallSolver.SolveAsync(walls, settings.Tier2 is null ? null : new WallCenterlineOptions { MaxThicknessMm = settings.Tier2.WallPairingMaxThicknessMm, ParallelToleranceDeg = settings.Tier2.AngleSnapToleranceDeg }, token).ConfigureAwait(false);
            var extraction = CadOpeningExtractor.Extract(
                sliceEntities,
                combinedBlocks,
                Category,
                sliceIndex,
                profile.Defaults.InteriorDoorWidthMm,
                1200);
            var candidateById = extraction.Candidates.ToDictionary(c => c.Insert.Id, StringComparer.Ordinal);
            var inserts = extraction.Candidates.Select(c => c.Insert).ToArray();
            var joined = await joins.SolveAsync(centerlines, inserts, settings.Tier2?.GapHealingToleranceMm ?? 100, token).ConfigureAwait(false);
            var sliceEntityById = sliceEntities.GroupBy(e => e.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

            openingDiagnosticWarnings.AddRange(extraction.Warnings);
            foreach (var c in extraction.Candidates.Where(c => c.Insert.IsUncertain))
            {
                foreach (var srcId in c.Insert.SourceEntityIds ?? []) deviationEntityIds.Add(srcId);
            }
            foreach (var u in joined.UnhostedOpenings)
            {
                var srcLabel = u.SourceEntityIds is { Count: > 0 } ? string.Join(",", u.SourceEntityIds) : u.Id;
                unhostedWarnings.Add($"Unhosted opening: {u.Id} (source: {srcLabel})");
                foreach (var srcId in u.SourceEntityIds ?? []) deviationEntityIds.Add(srcId);
            }
            foreach (var h in joined.Openings.Where(o => o.IsAmbiguousHost))
            {
                var wallsLabel = h.CandidateWallIds is { Count: > 0 } ? string.Join(", ", h.CandidateWallIds) : h.WallId;
                openingDiagnosticWarnings.Add($"Ambiguous host for opening {h.Id}: multiple candidate walls ({wallsLabel}); selected '{h.WallId}'.");
                if (candidateById.TryGetValue(h.Id, out var cand))
                {
                    foreach (var srcId in cand.Insert.SourceEntityIds ?? []) deviationEntityIds.Add(srcId);
                }
            }

            var wallElements = joined.Walls.Select(w =>
            {
                var midpoint = new Point2((w.Start.X + w.End.X) / 2, (w.Start.Y + w.End.Y) / 2);
                var source = NearestWallSource(wallSources, midpoint);
                var remap = source.Entity is null ? null : Remap(source.Entity);
                var family = remap?.Family ?? (source.Entity is null ? null : familyByLayer.GetValueOrDefault(source.Entity.Layer));
                var rule = settings.Tier3.FirstOrDefault(x => string.Equals(x.SourceWallType, family, StringComparison.OrdinalIgnoreCase));
                var hasExplicitHeight = remap is { HeightMm: > 0 };
                return new WallElement(w.Id, level.Id, w.Start, w.End, rule?.ThicknessMm ?? w.ThicknessMm, hasExplicitHeight ? remap!.HeightMm : storyHeight.HeightMm)
                {
                    TopLevelId = !hasExplicitHeight && (sliceIndex + 1 < planResolution.PlanSlices.Count || planResolution.PlanSlices.Count == 1)
                        ? (sliceIndex + 1 < planResolution.PlanSlices.Count ? planResolution.PlanSlices[sliceIndex + 1].LevelId : "level-2")
                        : null,
                    HeightSource = hasExplicitHeight ? HeightSourceTier.Extracted : storyHeight.SourceTier,
                    TypeName = rule?.NewWallTypeName ?? remap?.Family,
                    SourceTypeName = rule?.SourceWallType,
                    SourceEntityId = source.Entity?.Id,
                    SourceLayer = source.Entity?.Layer
                };
            }).ToArray();

            var openingElements = joined.Openings.Select(o =>
            {
                var candidate = candidateById[o.Id];
                var primarySource = candidate.Insert.SourceEntityId is not null && sliceEntityById.TryGetValue(candidate.Insert.SourceEntityId, out var se) ? se : null;
                var annotations = primarySource is null ? [] : primarySource.Attributes?.Select(a => a.Value).Prepend(primarySource.Text ?? string.Empty).ToArray() ?? [];
                var extracted = candidate.EvidencedHeightMm ?? annotations.Select(HeightAnnotationParser.ParseOpeningHeightMm).FirstOrDefault(value => value.HasValue);
                var fallback = o.Kind == OpeningKind.Door ? profile.Defaults.DoorHeadHeightMm : profile.Defaults.WindowHeadHeightMm - profile.Defaults.WindowSillHeightMm;
                var elementOverride = primarySource is null ? null : Remap(primarySource);
                var resolved = cascade.Resolve(new(elementOverride is { HeightMm: > 0 } ? elementOverride.HeightMm : extracted, fallback, null));
                var sill = o.Kind == OpeningKind.Door ? 0 : (elementOverride is { SillMm: > 0 } ? elementOverride.SillMm : (double?)null) ?? candidate.EvidencedSillMm ?? annotations.Select(HeightAnnotationParser.ParseSillHeightMm).FirstOrDefault(value => value.HasValue) ?? profile.Defaults.WindowSillHeightMm;
                foreach (var srcId in candidate.Insert.SourceEntityIds ?? [])
                {
                    heightBySourceEntityId[srcId] = resolved.SourceTier;
                }
                return new OpeningElement(o.Id, o.WallId, o.Kind, o.Position,
                    candidate.MeasuredWidthMm, resolved.HeightMm, sill)
                {
                    HeightSource = resolved.SourceTier,
                    FamilyName = elementOverride?.Family ?? candidate.FamilyName,
                    LevelId = level.Id,
                    SourceEntityId = candidate.Insert.SourceEntityId,
                    SourceEntityIds = candidate.Insert.SourceEntityIds,
                    OrientationDeg = candidate.Insert.OrientationDeg ?? o.WallAngleDeg,
                    FlipHand = candidate.Insert.FlipHand,
                    FlipFacing = candidate.Insert.FlipFacing
                };
            }).ToArray();

            // Detect silently dropped mapped source entities (#66)
            var consumedOpeningIds = extraction.ConsumedEntityIds.ToHashSet(StringComparer.Ordinal);
            foreach (var entity in sliceEntities)
            {
                var cat = Category(entity);
                string? dropReason = cat switch
                {
                    "WallsExterior" or "WallsInterior" or "WallsBoundary" or "CurtainWalls" when !Segments(entity).Any() => $"Unsupported or degenerate {cat} geometry ({entity.Type}).",
                    "Doors" or "Windows" when !consumedOpeningIds.Contains(entity.Id) => $"Entity ({entity.Type}) on {cat} layer did not form a recognized block or linework opening.",
                    "Columns" when !entity.Type.Equals("INSERT", StringComparison.OrdinalIgnoreCase) && !entity.Type.Equals("CIRCLE", StringComparison.OrdinalIgnoreCase) && !((entity.Type.Equals("LWPOLYLINE", StringComparison.OrdinalIgnoreCase) || entity.Type.Equals("POLYLINE2D", StringComparison.OrdinalIgnoreCase) || entity.Type.Equals("POLYLINE", StringComparison.OrdinalIgnoreCase)) && entity.IsClosed == true && entity.Points.Count >= 3) => $"Unsupported or unclosed column geometry ({entity.Type}).",
                    "Rooms" when !Segments(entity).Any() => $"Unsupported or degenerate {cat} boundary ({entity.Type}).",
                    _ => null
                };
                if (dropReason is not null)
                {
                    droppedEntityWarnings.Add($"Dropped entity {entity.Id} on layer '{entity.Layer}' ({cat}): {dropReason}");
                    deviationEntityIds.Add(entity.Id);
                }
            }

            var slabShaftRoof = SlabShaftRoofExtractor.Extract(
                sliceEntities,
                Category,
                Remap,
                level.Id,
                level.Name,
                slice.FloorRole,
                profile.Defaults,
                token);
            droppedEntityWarnings.AddRange(slabShaftRoof.Warnings);
            foreach (var devId in slabShaftRoof.DeviationEntityIds)
            {
                deviationEntityIds.Add(devId);
            }

            var nextSlice = sliceIndex + 1 < planResolution.PlanSlices.Count ? planResolution.PlanSlices[sliceIndex + 1] : null;
            var higherDatum = nextSlice is null
                ? planResolution.DatumEvidence
                    .Where(d => d.ElevationMm > level.ElevationMm + 1500.0)
                    .OrderBy(d => d.ElevationMm)
                    .FirstOrDefault()
                : null;
            var stairTopLevelId = nextSlice?.LevelId ?? (higherDatum is not null ? "level-roof-datum" : null);
            var stairHeightMm = nextSlice is not null
                ? nextSlice.ElevationMm - level.ElevationMm
                : higherDatum is not null
                    ? higherDatum.ElevationMm - level.ElevationMm
                    : (double?)null;

            var stairResult = StairExtractor.Extract(
                sliceEntities,
                Category,
                Remap,
                level.Id,
                level.Name,
                stairTopLevelId,
                stairHeightMm,
                profile.Defaults,
                token);
            droppedEntityWarnings.AddRange(stairResult.Warnings);
            foreach (var devId in stairResult.DeviationEntityIds)
            {
                deviationEntityIds.Add(devId);
            }

            var columnGraph = new RawCadGraph { Entities = sliceEntities.Where(e => Category(e) == "Columns").ToArray(), Blocks = combinedBlocks };
            var floorModel = await modelBuilder.BuildAsync(new SingleFloorInput
            {
                Level = level,
                CadGraph = columnGraph,
                ColumnLayers = sliceEntities.Where(e => Category(e) == "Columns").Select(e => e.Layer).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                SlabEdges = slabShaftRoof.SlabEdges,
                RoomEdges = sliceEntities.Where(e => Category(e) == "Rooms").SelectMany(Segments).ToArray(),
                Walls = wallElements,
                Openings = openingElements,
                Stairs = stairResult.Stairs,
                SlabThicknessMm = profile.Defaults.SlabThicknessMm,
                ColumnHeightMm = storyHeight.HeightMm
            }, token).ConfigureAwait(false);

            var overrideCandidates = new Dictionary<string, (CadEntity Entity, Tier1Override Remap)[]>(StringComparer.Ordinal);
            (CadEntity Entity, Tier1Override Remap)[] OverridesFor(string category)
            {
                if (overrideCandidates.TryGetValue(category, out var cached)) return cached;
                var list = settings.Tier1.Count == 0
                    ? []
                    : sliceEntities.Where(e => e.Points.Count > 0 && Category(e) == category)
                        .Select(e => (Entity: e, Remap: Remap(e)))
                        .Where(x => x.Remap is not null)
                        .Select(x => (x.Entity, x.Remap!)).ToArray();
                return overrideCandidates[category] = list;
            }
            Tier1Override? NearestOverride(Point2 position, string category, double maxDistance)
            {
                Tier1Override? best = null;
                string? bestId = null;
                var bestDist = double.PositiveInfinity;
                var limit = maxDistance * maxDistance;
                foreach (var (entity, remap) in OverridesFor(category))
                {
                    var d = double.PositiveInfinity;
                    foreach (var p in entity.Points)
                    {
                        var dx = p.X - position.X;
                        var dy = p.Y - position.Y;
                        var v = dx * dx + dy * dy;
                        if (v < d) d = v;
                    }
                    if (d > limit) continue;
                    if (d < bestDist || (d == bestDist && string.CompareOrdinal(entity.Id, bestId) < 0))
                    {
                        best = remap; bestDist = d; bestId = entity.Id;
                    }
                }
                return best;
            }

            var columns = floorModel.Columns.Select(column =>
            {
                var remap = NearestOverride(column.Position, "Columns", Math.Sqrt(column.WidthMm * column.WidthMm + column.DepthMm * column.DepthMm));
                var hasExplicitHeight = remap is { HeightMm: > 0 };
                return column with
                {
                    TopLevelId = !hasExplicitHeight && (sliceIndex + 1 < planResolution.PlanSlices.Count || planResolution.PlanSlices.Count == 1)
                        ? (sliceIndex + 1 < planResolution.PlanSlices.Count ? planResolution.PlanSlices[sliceIndex + 1].LevelId : "level-2")
                        : null,
                    HeightSource = hasExplicitHeight ? HeightSourceTier.Extracted : storyHeight.SourceTier,
                    HeightMm = hasExplicitHeight ? remap!.HeightMm : column.HeightMm,
                    FamilyName = remap?.Family
                };
            }).ToArray();
            var slabs = floorModel.FloorSlabs.Select(slab =>
            {
                var remap = slab.Boundary.Count == 0 ? null : NearestOverride(slab.Boundary[0], "Slabs", 1);
                return slab with
                {
                    FamilyName = remap?.Family,
                    ThicknessMm = remap is { HeightMm: > 0 } ? remap.HeightMm : slab.ThicknessMm,
                    HeightOffsetMm = remap is not null && double.IsFinite(remap.SillMm) ? remap.SillMm : slab.HeightOffsetMm
                };
            }).ToArray();

            floorInputs.Add(new FloorStackInput
            {
                LevelId = level.Id,
                LevelName = level.Name,
                ElevationMm = level.ElevationMm,
                Role = slice.FloorRole,
                BasePoint = slice.BasePoint,
                RotationDeg = 0, // Coordination transform already applied to entities.
                Walls = floorModel.Walls,
                Openings = floorModel.Openings,
                FloorSlabs = slabs,
                Rooms = floorModel.Rooms,
                Columns = columns,
                Stairs = floorModel.Stairs,
                ShaftFootprints = slabShaftRoof.ShaftFootprints,
                Roofs = slabShaftRoof.ExplicitRoofs,
                CadGraph = slice.Graph
            });
        }

        SemanticBuildingModel model;
        var stackingWarnings = new List<string>();
        var levelAssignments = planResolution.LevelAssignments.ToArray();
        var alignmentReportsByLevel = new Dictionary<string, FloorAlignmentReport>(StringComparer.Ordinal);

        if (floorInputs.Count > 0)
        {
            var solver = stackingSolver ?? new MultiStoryStackingSolver();
            var stacked = await solver.StackAsync(
                floorInputs,
                new MultiStoryStackingOptions
                {
                    Defaults = profile.Defaults,
                    TargetBasePoint = targetBasePoint,
                    AutoGenerateRoofs = false,
                    DetectSetbackRoofs = false,
                    Parapets = new NajdiParapetOptions { Enabled = false }
                },
                token).ConfigureAwait(false);
            model = stacked.Model;
            if (floorInputs.Count == 1 && model.Levels.Count == 1)
            {
                var baseLvl = model.Levels[0];
                var topElev = planResolution.DatumEvidence
                    .Where(d => d.ElevationMm > baseLvl.ElevationMm)
                    .Select(d => (double?)d.ElevationMm)
                    .FirstOrDefault() ?? (baseLvl.ElevationMm + (planResolution.PlanSlices[0].FloorRole == FloorRole.Ground ? profile.Defaults.FloorToFloorGroundMm : profile.Defaults.FloorToFloorTypicalMm));
                model = model with { Levels = [baseLvl, new BuildingLevel("level-2", "Level 2", topElev)] };
            }
            if (model.Stairs.Any(s => s.TopLevelId == "level-roof-datum") && model.Levels.All(l => l.Id != "level-roof-datum"))
            {
                var topSliceElev = model.Levels.Max(l => l.ElevationMm);
                var roofDatum = planResolution.DatumEvidence
                    .Where(d => d.ElevationMm > topSliceElev + 1500.0)
                    .OrderBy(d => d.ElevationMm)
                    .FirstOrDefault();
                if (roofDatum is not null)
                {
                    model = model with { Levels = [.. model.Levels, new BuildingLevel("level-roof-datum", "Roof", roofDatum.ElevationMm)] };
                }
            }
            stackingWarnings.AddRange(stacked.Warnings);

            foreach (var report in stacked.AlignmentReports)
            {
                alignmentReportsByLevel[report.LevelId] = report;
            }

            for (var i = 0; i < levelAssignments.Length; i++)
            {
                if (alignmentReportsByLevel.TryGetValue(levelAssignments[i].LevelId, out var alignReport))
                {
                    levelAssignments[i] = levelAssignments[i] with
                    {
                        AlignmentMethod = alignReport.Method.ToString(),
                        AlignmentResidualMm = alignReport.ResidualErrorMm,
                        IsAmbiguousAlignment = alignReport.IsAmbiguous,
                        AlignmentEvidence = alignReport.AlignmentEvidence
                    };
                }
            }
        }
        else
        {
            var fallbackLevel = new BuildingLevel("level-1", "Level 1", 0d);
            model = new SemanticBuildingModel { Levels = [fallbackLevel] };
        }

        var textSlices = planResolution.PlanSlices
            .Select(slice =>
            {
                alignmentReportsByLevel.TryGetValue(slice.LevelId, out var report);
                return new CadTextSlicePlacement(
                    slice.Graph,
                    slice.LevelId,
                    slice.LevelName,
                    report?.OffsetXMm ?? 0,
                    report?.OffsetYMm ?? 0,
                    report?.RotationDeg ?? 0);
            })
            .ToArray();
        var textResult = CadTextExtractor.Apply(
            textSlices,
            model,
            settings,
            layer =>
            {
                var layerRemap = settings.Tier1.LastOrDefault(x => x.ApplyToLayer && string.Equals(x.CadLayer, layer, StringComparison.OrdinalIgnoreCase));
                return layerRemap?.Category ?? categories.GetValueOrDefault(layer, "Unmapped");
            },
            token);
        model = textResult.Model;

        var activeEntities = planResolution.PlanSlices.Count > 0
            ? planResolution.PlanSlices.SelectMany(s => s.Graph.Entities).ToArray()
            : allEntities;
        var warnings = mappings.Where(m => m.IsUnmapped && activeEntities.Any(e => string.Equals(e.Layer, m.Layer, StringComparison.OrdinalIgnoreCase) && !IsExcluded(e) && Remap(e) is null)).Select(m => $"Unmapped layer: {m.Layer}")
            .Concat(unhostedWarnings)
            .Concat(openingDiagnosticWarnings)
            .Concat(droppedEntityWarnings)
            .Concat(stackingWarnings)
            .Concat(textResult.Warnings)
            .ToArray();
        var mappingsByLayer = mappings.ToDictionary(m => m.Layer, StringComparer.OrdinalIgnoreCase);
        var contentHints = LayerContentIndex.Build(activeEntities, combinedBlocks,
            mappings.Where(m => m.IsUnmapped).Select(m => m.Layer));
        var preflightInputs = activeEntities.Where(entity => Category(entity) != "Ignore").Select(entity =>
        {
            var mapping = mappingsByLayer[entity.Layer];
            var remap = Remap(entity);
            if (remap is not null) mapping = mapping with { Category = Category(entity), Family = remap.Family, IsUnmapped = false, UsesFallbackFamily = false };
            var activeCategory = Category(entity);
            var isSupportedProfileCategory = activeCategory is "WallsExterior" or "WallsInterior" or "WallsBoundary" or "CurtainWalls" or "Doors" or "Windows" or "Columns" or "Slabs" or "Roofs" or "Shafts" or "Stairs" or "Rooms" or "TextNotes" or "HeightAnnotations" or "Ignore";
            var suggestedCategory = mapping.IsUnmapped
                ? LayerSuggestions.Classify(mapping.Layer, contentHints.GetValueOrDefault(mapping.Layer))
                : activeCategory switch
                {
                    "WallsInterior" or "WallsExterior" or "WallsBoundary" or "CurtainWalls" => "Walls",
                    "Slabs" => "Floors",
                    "Doors" or "Windows" or "Columns" or "Roofs" or "Shafts" or "Stairs" or "Rooms" or "TextNotes" or "Ignore" => activeCategory,
                    _ => "Review"
                };
            return new PreflightElement(
                entity,
                mapping,
                [new SuggestedRemapping(suggestedCategory, mapping.IsUnmapped ? "" : mapping.Family)],
                IsAmbiguous: !mapping.IsUnmapped && !isSupportedProfileCategory,
                HasDeviation: deviationEntityIds.Contains(entity.Id),
                HeightSource: heightBySourceEntityId.TryGetValue(entity.Id, out var source) ? source : null);
        });
        var preflight = await new PreflightDiagnosticsEngine().DiagnoseAsync(preflightInputs, token).ConfigureAwait(false);
        return (model, warnings, preflight, textResult.Diagnostics, levelAssignments);
    }

    public Task<(SemanticBuildingModel Model, IReadOnlyList<string> Warnings, IReadOnlyList<PreflightDiagnostic> Preflight)> BuildModelAsync(IReadOnlyList<RawCadGraph> graphs, string profilePath, CancellationToken token) => BuildModelAsync(graphs, profilePath, ConversionOverrides.Empty, token);

    public Task<BuildRevitModelResponse> BuildRevitAsync(SemanticBuildingModel model, string? templatePath, string output, ConversionOverrides settings, CancellationToken token) =>
        BuildRevitAsync(model, templatePath, output, settings, overwriteExisting: false, jobId: null, token);

    public Task<BuildRevitModelResponse> BuildRevitAsync(SemanticBuildingModel model, string? templatePath, string output, ConversionOverrides settings, bool overwriteExisting, CancellationToken token) =>
        BuildRevitAsync(model, templatePath, output, settings, overwriteExisting, jobId: null, token);

    public async Task<BuildRevitModelResponse> BuildRevitAsync(SemanticBuildingModel model, string? templatePath, string output, ConversionOverrides settings, bool overwriteExisting, string? jobId, CancellationToken token) =>
        await bridge.SendCommandAsync("buildModel", new BuildRevitModelRequest(model, templatePath, output, JobId: jobId, DocumentOptions: settings.Tier2 is null ? new DocumentGenerationOptions(GenerateFloorPlans: true, GenerateElevations: false, GenerateSchedules: false, GenerateAnnotations: false, GenerateRoofPlan: false, GenerateSections: model.Stairs.Count > 0 ? 1 : 0) : new DocumentGenerationOptions(settings.Tier2.GenerateFloorPlans, settings.Tier2.GenerateElevations, settings.Tier2.GenerateSchedules, settings.Tier2.GenerateAnnotations, GenerateRoofPlan: true, GenerateSections: 2, GenerateSheets: false), OverwriteExisting: overwriteExisting),
            ReviteerJsonContext.Default.BuildRevitModelRequest, ReviteerJsonContext.Default.BuildRevitModelResponse, token).ConfigureAwait(false)
        ?? throw new InvalidDataException("RevitBridge returned an empty response.");

    public async Task<bool> RequestBuildCancelAsync(CancellationToken token)
    {
        var reply = await bridge.SendAsync(new(Guid.NewGuid().ToString("N"), "cancelBuild"), token).ConfigureAwait(false);
        return reply.Ok && string.Equals(reply.PayloadJson, "true", StringComparison.Ordinal);
    }

    /// <summary>Tier-1 storey height read from texts on a height-annotation layer (profile mapping, override or text disposition); the most common value wins.</summary>
    internal static double? AnnotatedStoryHeightMm(IEnumerable<CadEntity> entities, ConversionOverrides settings,
        Func<CadEntity, string> category, Func<CadEntity, bool> isExcluded)
    {
        var dispositions = settings.TextDispositions ?? [];
        bool IsHeightText(CadEntity e)
        {
            if (e.Type is not ("TEXT" or "MTEXT") || isExcluded(e)) return false;
            var rule = dispositions.LastOrDefault(x => !x.ApplyToLayer && string.Equals(x.ElementId, e.Id, StringComparison.Ordinal))
                ?? dispositions.LastOrDefault(x => x.ApplyToLayer && string.Equals(x.CadLayer, e.Layer, StringComparison.OrdinalIgnoreCase));
            return rule is not null ? rule.Disposition == CadTextDisposition.HeightAnnotation : category(e) == "HeightAnnotations";
        }
        var heights = entities.Where(IsHeightText).Select(e => HeightAnnotationParser.ParseStoryHeightMm(e.Text))
            .Where(h => h.HasValue).Select(h => h!.Value).ToArray();
        return heights.Length == 0 ? null
            : heights.GroupBy(h => h).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).First().Key;
    }

    private static IEnumerable<BoundarySegment> Segments(CadEntity entity) =>
        CadCurveTessellator.ExtractSegments(entity).Select(s => new BoundarySegment(s.Start, s.End));

    private static (CadEntity Entity, BoundarySegment Segment) NearestWallSource(
        IReadOnlyList<(CadEntity Entity, BoundarySegment Segment)> sources, Point2 midpoint)
    {
        (CadEntity Entity, BoundarySegment Segment) best = default;
        var bestDist = double.PositiveInfinity;
        foreach (var candidate in sources)
        {
            var d = DistanceToSegment(midpoint, candidate.Segment);
            if (best.Entity is null || d < bestDist || (d == bestDist && string.CompareOrdinal(candidate.Entity.Id, best.Entity.Id) < 0))
            {
                best = candidate; bestDist = d;
            }
        }
        return best;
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
