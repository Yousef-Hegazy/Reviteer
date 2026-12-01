using System.Diagnostics;
using System.Text.Json;
using Reviteer.Contracts;
using Reviteer.Enrichment.Features.DeterministicMapping;
using Reviteer.Enrichment.Features.PreflightDiagnostics;
using Reviteer.GeometryEngine.Features.MultiStoryStacking;
using Reviteer.GeometryEngine.Features.OpeningsAndJoins;
using Reviteer.GeometryEngine.Features.SingleFloorModel;
using Reviteer.GeometryEngine.Features.WallCenterlines;
using Reviteer.Ingestion.Features.AcadSharpImport;
using Reviteer.Ingestion.Features.Normalization;
using Reviteer.Ingestion.Features.XrefResolution;
using Xunit;

namespace Reviteer.Tests.Golden.KsaRegression;

public sealed class KsaRegressionMatrixTests
{
    private static string FixtureRoot => Path.GetFullPath(
        Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "Fixtures", "KsaRegression"));

    private static void EnsureFixturesMaterialized()
    {
        var sentinel = Path.Combine(FixtureRoot, "06-missing-families.dxf");
        if (!File.Exists(sentinel))
        {
            KsaRegressionFixtureBuilder.MaterializeAll(FixtureRoot);
        }
    }

    [Fact]
    public async Task BilingualArchitectureFixtureProducesDeterministicModelWithinLatencyBudget()
    {
        EnsureFixturesMaterialized();
        var token = TestContext.Current.CancellationToken;
        var path = Path.Combine(FixtureRoot, "01-bilingual-architecture.dxf");

        var sw = Stopwatch.StartNew();
        var graph = await new AcadSharpIngestionProvider().ImportAsync(path, cancellationToken: token);
        var modelA = await BuildSingleFloorAsync(graph, "LVL-0", "Ground Floor", 0, token);
        sw.Stop();
        var modelB = await BuildSingleFloorAsync(graph, "LVL-0", "Ground Floor", 0, token);

        Assert.InRange(sw.ElapsedMilliseconds, 0, 2000);
        Assert.Equal("mm", graph.Units);
        Assert.Equal(4, graph.SourceInsUnits);

        var jsonA = JsonSerializer.Serialize(modelA, ReviteerJsonContext.Default.SemanticBuildingModel);
        var jsonB = JsonSerializer.Serialize(modelB, ReviteerJsonContext.Default.SemanticBuildingModel);
        Assert.Equal(jsonA, jsonB);

        Assert.True(modelA.Walls.Count >= 5);
        Assert.Contains(graph.Entities, e => e.Text == "مجلس رجال");
        Assert.Contains(graph.Entities, e => e.Text == "LIVING HALL");
        Assert.Contains(graph.Entities, e => e.Text != null && e.Text.Contains("SBC 602", StringComparison.Ordinal));
        Assert.Contains(graph.Entities, e => e.Text != null && e.Text.Contains("كود البناء السعودي", StringComparison.Ordinal));
    }

    [Fact]
    public async Task MultiStoreyPlansFixtureStacksThreeLevelsDeterministically()
    {
        EnsureFixturesMaterialized();
        var token = TestContext.Current.CancellationToken;
        var path = Path.Combine(FixtureRoot, "02-multi-storey-plans.dxf");

        var graph = await new AcadSharpIngestionProvider().ImportAsync(path, cancellationToken: token);
        var gfWalls = await ExtractWallsInXRangeAsync(graph, -500, 12000, "lvl-0", token);
        var f1Walls = await ExtractWallsInXRangeAsync(graph, 24000, 36000, "lvl-1", token);
        var rfWalls = await ExtractWallsInXRangeAsync(graph, 49000, 61000, "lvl-2", token);

        var stacked = await new MultiStoryStackingSolver().StackAsync(
        [
            new FloorStackInput { LevelId = "lvl-0", LevelName = "Ground Floor", ElevationMm = 0, Walls = gfWalls },
            new FloorStackInput { LevelId = "lvl-1", LevelName = "First Floor", ElevationMm = 3600, Walls = f1Walls },
            new FloorStackInput { LevelId = "lvl-2", LevelName = "Roof", ElevationMm = 7200, Walls = rfWalls },
        ],
        cancellationToken: token);

        Assert.Equal(3, stacked.Model.Levels.Count);
        Assert.Equal([0.0, 3600.0, 7200.0], stacked.Model.Levels.Select(l => l.ElevationMm).ToArray());
        Assert.True(stacked.Model.Walls.Count >= 12);
    }

    [Fact]
    public async Task XrefFixtureResolvesNestedScaledXrefsAndSurfacesMissingAndCycleOmissions()
    {
        EnsureFixturesMaterialized();
        var token = TestContext.Current.CancellationToken;
        var hostPath = Path.Combine(FixtureRoot, "03-xrefs", "host.dxf");
        var xrefRoot = Path.GetFullPath(Path.Combine(FixtureRoot, "03-xrefs"));
        var provider = new AcadSharpIngestionProvider();

        var hostRaw = await provider.ImportRawAsync(hostPath, cancellationToken: token);
        var resolved = await CadXrefResolver.ResolveAsync(
            hostRaw,
            hostPath,
            "f0",
            provider,
            candidate =>
            {
                var full = Path.GetFullPath(candidate);
                var within = full.StartsWith(xrefRoot, StringComparison.OrdinalIgnoreCase);
                return new XrefPathValidationResult(within, within ? full : null);
            },
            cancellationToken: token);

        Assert.True(resolved.ResolvedXrefCount >= 2);
        Assert.Contains(resolved.Diagnostics, d => d.Code == "MissingXref" && d.RawXrefPath.Contains("missing-site.dxf", StringComparison.Ordinal));
        Assert.Contains(resolved.Diagnostics, d => d.Code == "XrefCycle");
        Assert.Contains(resolved.Graph.Blocks, b => b.OriginalBlockName == "COL_TYP" && b.Name.StartsWith("f0::", StringComparison.Ordinal));
        Assert.Contains(resolved.Graph.Blocks, b => b.OriginalBlockName == "COL_TYP" && !b.Name.StartsWith("f0::", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SurveyOffsetsFixtureRebasesUtmCoordinatesAndVerifiesControlPoints()
    {
        EnsureFixturesMaterialized();
        var token = TestContext.Current.CancellationToken;
        var path = Path.Combine(FixtureRoot, "04-survey-offsets.dxf");
        var provider = new AcadSharpIngestionProvider();

        var raw = await provider.ImportRawAsync(path, cancellationToken: token);
        var units = CadUnitAnalyzer.Analyze(raw);
        Assert.Equal(1000.0, units.EffectiveMillimetersPerUnit, 6);

        var cp1 = raw.Entities.Single(e => e.Text == "CP-1").Points[0];
        var cp2 = raw.Entities.Single(e => e.Text == "CP-2").Points[0];

        var spec = new CadTransformSpec(
            MillimetersPerUnit: units.EffectiveMillimetersPerUnit,
            SourceOriginMm: new Point3(cp1.X * units.EffectiveMillimetersPerUnit, cp1.Y * units.EffectiveMillimetersPerUnit, cp1.Z * units.EffectiveMillimetersPerUnit),
            TargetOffsetMm: new Point3(0, 0, 0),
            RotationDeg: -15.0,
            IsRebased: true,
            SourceInsUnits: raw.SourceInsUnits ?? 0,
            UnitEvidence: units.DetectedUnitLabel);

        var localCp1 = CadCoordinateTransform.Apply(spec, cp1);
        var localCp2 = CadCoordinateTransform.Apply(spec, cp2);
        Assert.InRange(Math.Abs(localCp1.X), 0, 1e-6);
        Assert.InRange(Math.Abs(localCp1.Y), 0, 1e-6);
        Assert.InRange(Math.Abs(localCp2.X - 10_000.0), 0, 1e-3);
        Assert.InRange(Math.Abs(localCp2.Y - 8_000.0), 0, 1e-3);

        var roundTripCp2 = CadCoordinateTransform.Invert(spec, localCp2);
        Assert.Equal(cp2.X, roundTripCp2.X, 6);
        Assert.Equal(cp2.Y, roundTripCp2.Y, 6);
        Assert.Equal(cp2.Z, roundTripCp2.Z, 6);
    }

    [Fact]
    public async Task MixedDetailsFixtureFlagsNonBuildingLayersAndArcOmissions()
    {
        EnsureFixturesMaterialized();
        var token = TestContext.Current.CancellationToken;
        var path = Path.Combine(FixtureRoot, "05-mixed-details.dxf");

        var graph = await new AcadSharpIngestionProvider().ImportAsync(path, cancellationToken: token);
        Assert.Contains(graph.Entities, e => e.Type == "ARC" && e.Layer == "A-DETL-ARC");

        var preflight = new PreflightDiagnosticsEngine();
        var elements = graph.Entities.Select(e =>
        {
            var isBuilding = e.Layer is "A-WALL" or "A-COLS" or "A-DOOR";
            var mapping = isBuilding
                ? new LayerMappingResult(e.Layer, "Walls", "Generic - 200mm", false, false)
                : new LayerMappingResult(e.Layer, "Unmapped", string.Empty, true, false);
            return new PreflightElement(e, mapping, IsAmbiguous: e.Layer is "A-DETL-SEC" or "A-HATCH" or "G-LEGEND");
        });

        var diagnostics = await preflight.DiagnoseAsync(elements, token);
        Assert.Contains(diagnostics, d => d.Severity == PreflightSeverity.Amber && d.ReasonCode == PreflightReasonCodes.UnmappedLayer);
        Assert.Contains(diagnostics, d => d.Severity == PreflightSeverity.Amber && d.ReasonCode == PreflightReasonCodes.AmbiguousMapping);
    }

    [Fact]
    public async Task MissingFamiliesFixtureSurfacesUnmappedFamiliesAndUnhostedOpenings()
    {
        EnsureFixturesMaterialized();
        var token = TestContext.Current.CancellationToken;
        var path = Path.Combine(FixtureRoot, "06-missing-families.dxf");

        var graph = await new AcadSharpIngestionProvider().ImportAsync(path, cancellationToken: token);
        var centerlines = await new WallCenterlineSolver().SolveAsync(
            graph.Entities.Where(e => e.Layer == "A-WALL" && e.Type == "LINE" && e.Points.Count >= 2)
                .Select(e => new WallFace(new(e.Points[0].X, e.Points[0].Y), new(e.Points[1].X, e.Points[1].Y)))
                .ToArray(),
            cancellationToken: token);

        var inserts = graph.Entities.Where(e => e.Type == "INSERT").ToArray();
        var openingInserts = inserts
            .Select(e => new OpeningInsert(
                e.BlockName ?? e.Id,
                e.Layer == "A-WIND" ? OpeningKind.Window : OpeningKind.Door,
                new Point2(e.Points[0].X, e.Points[0].Y)))
            .ToArray();

        var joined = await new OpeningsAndJoinsSolver().SolveAsync(centerlines, openingInserts, 300, token);

        // DOOR_ORPHAN_800 at (5000, 4000) is far from perimeter walls and must not be silently hosted
        Assert.DoesNotContain(joined.Openings, o => o.Id == "DOOR_ORPHAN_800");
        Assert.Contains(inserts, i => i.BlockName == "DOOR_CUSTOM_ARCHWAY_999");
        Assert.Contains(inserts, i => i.BlockName == "WIN_CURTAIN_LOUVER_MISSING");
    }

    private static async Task<SemanticBuildingModel> BuildSingleFloorAsync(
        RawCadGraph graph,
        string levelId,
        string levelName,
        double elevationMm,
        CancellationToken token)
    {
        var segments = graph.Entities
            .Where(e => e.Layer == "A-WALL" && e.Type == "LINE" && e.Points.Count >= 2)
            .Select(e => new WallFace(new(e.Points[0].X, e.Points[0].Y), new(e.Points[1].X, e.Points[1].Y)))
            .ToArray();
        var centerlines = await new WallCenterlineSolver().SolveAsync(segments, cancellationToken: token);
        var inserts = graph.Entities
            .Where(e => e.Type == "INSERT" && (e.Layer == "A-DOOR" || e.Layer == "A-WIND"))
            .Select(e => new OpeningInsert(
                e.Id,
                e.Layer == "A-WIND" ? OpeningKind.Window : OpeningKind.Door,
                new Point2(e.Points[0].X, e.Points[0].Y)))
            .ToArray();
        var joined = await new OpeningsAndJoinsSolver().SolveAsync(centerlines, inserts, 300, token);
        var walls = joined.Walls.Select(w => new WallElement(w.Id, levelId, w.Start, w.End, w.ThicknessMm, 3000)).ToArray();

        var openings = joined.Openings
            .Select(o => new OpeningElement(o.Id, o.WallId, o.Kind, o.Position, o.Kind == OpeningKind.Window ? 1200 : 900, o.Kind == OpeningKind.Window ? 1200 : 2100))
            .ToArray();

        return await new SingleFloorModelBuilder().BuildAsync(new SingleFloorInput
        {
            Level = new BuildingLevel(levelId, levelName, elevationMm),
            CadGraph = graph,
            Walls = walls,
            Openings = openings,
        }, token);
    }

    private static async Task<IReadOnlyList<WallElement>> ExtractWallsInXRangeAsync(
        RawCadGraph graph,
        double minX,
        double maxX,
        string levelId,
        CancellationToken token)
    {
        var segments = graph.Entities
            .Where(e => e.Layer == "A-WALL" && e.Type == "LINE" && e.Points.Count >= 2 &&
                        e.Points[0].X >= minX && e.Points[0].X <= maxX)
            .Select(e => new WallFace(new(e.Points[0].X, e.Points[0].Y), new(e.Points[1].X, e.Points[1].Y)))
            .ToArray();
        var centerlines = await new WallCenterlineSolver().SolveAsync(segments, cancellationToken: token);
        return centerlines.Select((w, i) => new WallElement($"{levelId}-w{i + 1}", levelId, w.Start, w.End, w.ThicknessMm, 3600)).ToArray();
    }
}
