using ACadSharp;
using ACadSharp.Blocks;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using Reviteer.Contracts;
using Reviteer.Ingestion.Features.AcadSharpImport;
using Reviteer.Ingestion.Features.Normalization;
using Reviteer.Ingestion.Features.XrefResolution;
using Xunit;

namespace Reviteer.Tests.Golden;

public sealed class CadCoordinationIngestionTests
{
    [Fact]
    public void CoordinateTransformIsExactInverseAcrossScaleOriginRotationAndOffset()
    {
        var spec = new CadTransformSpec(
            MillimetersPerUnit: 1000.0,
            SourceOriginMm: new Point3(467_500_000, 2_732_100_000, 620_000),
            TargetOffsetMm: new Point3(1_250, -3_400, 3_600),
            RotationDeg: 27.5,
            IsRebased: true,
            SourceInsUnits: 6,
            UnitEvidence: "test");

        var raw = new Point3(467_512.3456, 2_732_118.789, 623.5);
        var canonical = CadCoordinateTransform.Apply(spec, raw);
        var roundTrip = CadCoordinateTransform.Invert(spec, canonical);

        Assert.Equal(raw.X, roundTrip.X, 6);
        Assert.Equal(raw.Y, roundTrip.Y, 6);
        Assert.Equal(raw.Z, roundTrip.Z, 6);
        Assert.InRange(Math.Abs(canonical.X), 0, 50_000);
        Assert.InRange(Math.Abs(canonical.Y), 0, 50_000);
    }

    [Fact]
    public void UnitAnalyzerDetectsUnitlessContradictoryAndKnownDistanceScales()
    {
        var unitlessGraph = new RawCadGraph
        {
            SourceInsUnits = 0,
            Units = "raw",
            Entities =
            [
                new CadEntity("1", "A-WALL", "LINE", [new(0, 0, 0), new(12, 0, 0)]),
                new CadEntity("2", "A-DOOR", "INSERT", [new(2, 0, 0)], BlockName: "DOOR_900")
            ],
            Blocks =
            [
                new CadBlock("DOOR_900", [new CadEntity("b1", "A-DOOR", "LINE", [new(0, 0, 0), new(0.9, 0, 0)])], [])
            ]
        };

        var unitless = CadUnitAnalyzer.Analyze(unitlessGraph);
        Assert.Equal(CadUnitResolutionStatus.UnitlessNeedsScale, unitless.Status);
        Assert.Equal(1000.0, unitless.SuggestedMillimetersPerUnit);
        Assert.NotEmpty(unitless.BlockingReasons);

        var explicitMeters = CadUnitAnalyzer.Analyze(unitlessGraph, explicitMillimetersPerUnit: 1000);
        Assert.Equal(CadUnitResolutionStatus.ExplicitOverride, explicitMeters.Status);
        Assert.Equal(1000.0, explicitMeters.EffectiveMillimetersPerUnit);
        Assert.Empty(explicitMeters.BlockingReasons);

        var contradictoryGraph = unitlessGraph with { SourceInsUnits = 4 }; // claims mm while door is 0.9 units
        var contradictory = CadUnitAnalyzer.Analyze(contradictoryGraph);
        Assert.Equal(CadUnitResolutionStatus.ContradictoryUnits, contradictory.Status);
        Assert.Equal(1000.0, contradictory.SuggestedMillimetersPerUnit);
        Assert.NotEmpty(contradictory.BlockingReasons);

        var failedCheck = CadUnitAnalyzer.Analyze(
            contradictoryGraph,
            knownDistanceCheck: new KnownDistanceCheck(10.0, 10_000.0, 0, 0, false));
        Assert.Equal(CadUnitResolutionStatus.ContradictoryUnits, failedCheck.Status);
        Assert.False(failedCheck.KnownDistanceCheck!.Passed);

        var derivedCheck = CadUnitAnalyzer.Analyze(
            unitlessGraph,
            knownDistanceCheck: new KnownDistanceCheck(10.0, 10_000.0, 0, 0, false, ApplyDerivedScale: true));
        Assert.Equal(CadUnitResolutionStatus.KnownDistanceVerified, derivedCheck.Status);
        Assert.Equal(1000.0, derivedCheck.EffectiveMillimetersPerUnit);
        Assert.True(derivedCheck.KnownDistanceCheck!.Passed);
        Assert.Empty(derivedCheck.BlockingReasons);
    }

    [Fact]
    public async Task XrefResolverResolvesNestedRelativeXrefsNamespacesCollidingBlocksAndReportsMissingOrCycles()
    {
        var root = Path.Combine(Path.GetTempPath(), $"reviteer-xref-{Guid.NewGuid():N}");
        var refsDir = Path.Combine(root, "refs");
        var subDir = Path.Combine(refsDir, "sub");
        Directory.CreateDirectory(subDir);

        try
        {
            var token = TestContext.Current.CancellationToken;
            var provider = new AcadSharpIngestionProvider();

            // 1. Leaf XREF in meters with a colliding block name "ColSym" (600x600mm = 0.6x0.6m)
            var corePath = Path.Combine(subDir, "core.dxf");
            WriteDxf(corePath, ACadSharp.Types.Units.UnitsType.Meters, doc =>
            {
                AddRectBlock(doc, "ColSym", 0.6, 0.6);
                doc.Entities.Add(new Insert(doc.BlockRecords["ColSym"])
                {
                    InsertPoint = new CSMath.XYZ(1.0, 0.0, 0.0), // (1000, 0, 0) mm in core
                    Layer = EnsureLayer(doc, "S-COL")
                });
                doc.Entities.Add(new Line(new CSMath.XYZ(0, 0, 0), new CSMath.XYZ(2, 0, 0))
                {
                    Layer = EnsureLayer(doc, "A-WALL")
                });
            });

            // 2. Mid XREF in mm referencing sub\core.dxf at (2000, 1000) rotated 90 deg
            var wingPath = Path.Combine(refsDir, "wing.dxf");
            WriteDxf(wingPath, ACadSharp.Types.Units.UnitsType.Millimeters, doc =>
            {
                var xrefBlock = new BlockRecord("xref_core");
                xrefBlock.BlockEntity.XRefPath = Path.Combine("sub", "core.dxf");
                doc.BlockRecords.Add(xrefBlock);
                doc.Entities.Add(new Insert(xrefBlock)
                {
                    InsertPoint = new CSMath.XYZ(2000, 1000, 0),
                    Rotation = Math.PI / 2.0,
                    Layer = EnsureLayer(doc, "0")
                });
            });

            // 3. Host DXF in mm with colliding block "ColSym" (300x300mm), relative wing.dxf at (10000, 5000), and missing XREF
            var hostPath = Path.Combine(root, "host.dxf");
            WriteDxf(hostPath, ACadSharp.Types.Units.UnitsType.Millimeters, doc =>
            {
                AddRectBlock(doc, "ColSym", 300, 300);
                doc.Entities.Add(new Insert(doc.BlockRecords["ColSym"])
                {
                    InsertPoint = new CSMath.XYZ(500, 500, 0),
                    Layer = EnsureLayer(doc, "S-COL")
                });

                var wingBlock = new BlockRecord("xref_wing");
                wingBlock.BlockEntity.XRefPath = Path.Combine("refs", "wing.dxf");
                doc.BlockRecords.Add(wingBlock);
                doc.Entities.Add(new Insert(wingBlock)
                {
                    InsertPoint = new CSMath.XYZ(10000, 5000, 0),
                    Layer = EnsureLayer(doc, "0")
                });

                var missingBlock = new BlockRecord("xref_missing");
                missingBlock.BlockEntity.XRefPath = Path.Combine("refs", "missing.dxf");
                doc.BlockRecords.Add(missingBlock);
                doc.Entities.Add(new Insert(missingBlock)
                {
                    InsertPoint = new CSMath.XYZ(0, 0, 0),
                    Layer = EnsureLayer(doc, "0")
                });
            });

            var hostRaw = await provider.ImportRawAsync(hostPath, cancellationToken: token);
            var resolved = await CadXrefResolver.ResolveAsync(
                hostRaw,
                hostPath,
                "f0",
                provider,
                candidate =>
                {
                    var full = Path.GetFullPath(candidate);
                    var within = full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
                    return new XrefPathValidationResult(within, within ? full : null);
                },
                cancellationToken: token);

            // Both "ColSym" blocks exist in distinct namespaces without colliding!
            Assert.Contains(resolved.Graph.Blocks, b => b.Name == "f0::ColSym" && b.OriginalBlockName == "ColSym");
            Assert.Contains(resolved.Graph.Blocks, b => b.Name == "f2::ColSym" && b.OriginalBlockName == "ColSym");

            // Nested transform for core.dxf line (0,0)->(2000,0):
            // wing rotates core +90 deg and shifts (+2000, +1000): (0,0)->(2000,1000), (2000,0)->(2000,3000)
            // host shifts (+10000, +5000): (12000,6000)->(12000,8000)
            var coreWall = Assert.Single(resolved.Graph.Entities, e => e.Type == "LINE" && e.Layer == "A-WALL");
            Assert.Equal(12000, coreWall.Points[0].X, 4);
            Assert.Equal(6000, coreWall.Points[0].Y, 4);
            Assert.Equal(12000, coreWall.Points[1].X, 4);
            Assert.Equal(8000, coreWall.Points[1].Y, 4);

            // Core column insert at (1000,0) -> wing (2000,2000) -> host (12000,7000)
            var coreInsert = Assert.Single(resolved.Graph.Entities, e => e.Type == "INSERT" && e.BlockName == "f2::ColSym");
            Assert.Equal(12000, coreInsert.Points[0].X, 4);
            Assert.Equal(7000, coreInsert.Points[0].Y, 4);

            Assert.Equal(2, resolved.ResolvedXrefCount);
            Assert.Contains(resolved.Diagnostics, d => d.Code == "MissingXref" && d.RawXrefPath.Contains("missing.dxf", StringComparison.Ordinal));

            // 4. Cycle XREF test: a.dxf -> b.dxf -> a.dxf
            var aPath = Path.Combine(root, "cycle_a.dxf");
            var bPath = Path.Combine(root, "cycle_b.dxf");
            WriteDxf(aPath, ACadSharp.Types.Units.UnitsType.Millimeters, doc =>
            {
                var blk = new BlockRecord("xref_b");
                blk.BlockEntity.XRefPath = "cycle_b.dxf";
                doc.BlockRecords.Add(blk);
                doc.Entities.Add(new Insert(blk) { InsertPoint = new CSMath.XYZ(0, 0, 0) });
            });
            WriteDxf(bPath, ACadSharp.Types.Units.UnitsType.Millimeters, doc =>
            {
                var blk = new BlockRecord("xref_a");
                blk.BlockEntity.XRefPath = "cycle_a.dxf";
                doc.BlockRecords.Add(blk);
                doc.Entities.Add(new Insert(blk) { InsertPoint = new CSMath.XYZ(0, 0, 0) });
            });

            var cycleRaw = await provider.ImportRawAsync(aPath, cancellationToken: token);
            var cycleResult = await CadXrefResolver.ResolveAsync(
                cycleRaw,
                aPath,
                "f0",
                provider,
                candidate => new XrefPathValidationResult(true, Path.GetFullPath(candidate)),
                cancellationToken: token);

            var cycleDiag = Assert.Single(cycleResult.Diagnostics, d => d.Code == "XrefCycle");
            Assert.Equal(["cycle_a.dxf", "cycle_b.dxf", "cycle_a.dxf"], cycleDiag.Chain);
            Assert.NotEmpty(cycleResult.BlockingReasons);
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }
    }

    private static Layer EnsureLayer(CadDocument doc, string name)
    {
        if (doc.Layers.TryGetValue(name, out var existing)) return existing;
        var created = new Layer(name);
        doc.Layers.Add(created);
        return created;
    }

    private static void AddRectBlock(CadDocument doc, string name, double w, double h)
    {
        var blk = new BlockRecord(name);
        var layer = EnsureLayer(doc, "S-COL");
        var poly = new LwPolyline
        {
            IsClosed = true,
            Layer = layer
        };
        poly.Vertices.Add(new LwPolyline.Vertex(new CSMath.XY(-w / 2, -h / 2)));
        poly.Vertices.Add(new LwPolyline.Vertex(new CSMath.XY(w / 2, -h / 2)));
        poly.Vertices.Add(new LwPolyline.Vertex(new CSMath.XY(w / 2, h / 2)));
        poly.Vertices.Add(new LwPolyline.Vertex(new CSMath.XY(-w / 2, h / 2)));
        blk.Entities.Add(poly);
        doc.BlockRecords.Add(blk);
    }

    private static void WriteDxf(string path, ACadSharp.Types.Units.UnitsType units, Action<CadDocument> configure)
    {
        var doc = new CadDocument();
        doc.Header.InsUnits = units;
        configure(doc);
        using var writer = new DxfWriter(path, doc, false);
        writer.Write();
    }
}
