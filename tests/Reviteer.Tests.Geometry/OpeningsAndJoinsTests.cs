using Reviteer.Contracts;
using Reviteer.GeometryEngine.Features.OpeningsAndJoins;
using Reviteer.GeometryEngine.Features.WallCenterlines;
using Xunit;

namespace Reviteer.Tests.Geometry;

public sealed class OpeningsAndJoinsTests
{
    [Theory]
    [InlineData(0, 0, 100, 0, 100, 0, 100, 100, 2)]
    [InlineData(0, 0, 100, 0, 50, 0, 50, 100, 3)]
    [InlineData(0, 0, 100, 0, 50, -50, 50, 50, 4)]
    [InlineData(0, 0, 100, 0, 104, 0, 200, 0, 2)]
    public async Task NodesCornersAndHealsGaps(double x1, double y1, double x2, double y2, double x3, double y3, double x4, double y4, int count)
    {
        var result = await new OpeningsAndJoinsSolver().SolveAsync([Wall(x1, y1, x2, y2), Wall(x3, y3, x4, y4)], [], 5, TestContext.Current.CancellationToken);
        Assert.Equal(count, result.Walls.Count);
        Assert.Contains(result.Walls.SelectMany(w => new[] { w.Start, w.End }).GroupBy(p => p), g => g.Count() >= 2);
    }

    [Fact]
    public async Task HostsNearestOpeningAndReportsUnmatched()
    {
        var result = await new OpeningsAndJoinsSolver().SolveAsync([Wall(0, 0, 100, 0)], [new("door", OpeningKind.Door, new(25, 3)), new("window", OpeningKind.Window, new(80, -4)), new("far", OpeningKind.Door, new(50, 20))], 5, TestContext.Current.CancellationToken);
        Assert.Equal(2, result.Openings.Count);
        Assert.Equal("wall-000001", result.Openings[0].WallId);
        Assert.Equal(25, result.Openings[0].OffsetMm);
        Assert.Equal(new Point2(25, 0), result.Openings[0].Position);
        Assert.Single(result.UnhostedOpenings);
    }

    [Fact]
    public async Task CollapsesNearCoincidentIntersectionCutsWithoutLeavingGapsOrSlivers()
    {
        var walls = new[]
        {
            new WallCenterline(new(0, 0), new(1000, 0), 200, 0),
            new WallCenterline(new(1100, 0.01), new(2000, 0.01), 200, 0),
            new WallCenterline(new(1050, 100), new(1050, 2000), 200, 90),
        };

        var result = await new OpeningsAndJoinsSolver().SolveAsync(walls, [], 100, TestContext.Current.CancellationToken);

        Assert.Equal(3, result.Walls.Count);
        Assert.All(result.Walls, w => Assert.True(Math.Sqrt(Math.Pow(w.End.X - w.Start.X, 2) + Math.Pow(w.End.Y - w.Start.Y, 2)) >= 900));
    }

    [Fact]
    public async Task DeterministicAcrossInputOrderAndDirection()
    {
        var solver = new OpeningsAndJoinsSolver();
        var a = await solver.SolveAsync([Wall(0, 0, 100, 0), Wall(50, -50, 50, 50)], [new("d", OpeningKind.Door, new(25, 1))], 5, TestContext.Current.CancellationToken);
        var b = await solver.SolveAsync([Wall(50, 50, 50, -50), Wall(100, 0, 0, 0)], [new("d", OpeningKind.Door, new(25, 1))], 5, TestContext.Current.CancellationToken);
        Assert.Equal(a.Walls, b.Walls);
        Assert.Equal(a.Openings, b.Openings);
    }

    [Fact]
    public async Task OrientationPrefersAlignedWallAndFlagsAmbiguousHost()
    {
        var solver = new OpeningsAndJoinsSolver();
        var horizontal = new WallCenterline(new(0, 0), new(2000, 0), 200, 0);
        var vertical = new WallCenterline(new(1000, -1000), new(1000, 1000), 200, 90);
        var insert = new OpeningInsert("win-1", OpeningKind.Window, new(1002, 200)) { OrientationDeg = 90 };
        var result = await solver.SolveAsync([horizontal, vertical], [insert], 50, TestContext.Current.CancellationToken);

        var hosted = Assert.Single(result.Openings);
        Assert.Equal(90, hosted.WallAngleDeg);
        Assert.False(hosted.IsAmbiguousHost);

        var parallel1 = new WallCenterline(new(0, 0), new(2000, 0), 200, 0);
        var parallel2 = new WallCenterline(new(0, 8), new(2000, 8), 200, 0);
        var ambig = await solver.SolveAsync([parallel1, parallel2], [new("d-ambig", OpeningKind.Door, new(500, 4)) { OrientationDeg = 0 }], 50, TestContext.Current.CancellationToken);
        var ambigHosted = Assert.Single(ambig.Openings);
        Assert.True(ambigHosted.IsAmbiguousHost);
        Assert.Equal(2, ambigHosted.CandidateWallIds?.Count);
    }

    [Fact]
    public void ExtractsBlockAttributesAndLineworkOpeningsDeterministically()
    {
        var entities = new CadEntity[]
        {
            new("ins-1", "A-WIND", "INSERT", [new(1000, 0, 0)], BlockName: "WIN_BLK")
            {
                RotationDeg = 0,
                Scale = new(1, -1, 1),
                Attributes = [new("SIZE", "600x1100"), new("SILL", "1200")]
            },
            new("arc-1", "A-DOOR", "ARC", [new(3000, 0, 0)]) { RadiusMm = 900, StartAngleDeg = 0, EndAngleDeg = 90 },
            new("leaf-1", "A-DOOR", "LINE", [new(3000, 0, 0), new(3000, 900, 0)]),
            new("jamb-1", "A-WIND", "LINE", [new(5329.8, 49973.4, 0), new(5329.8, 50173.4, 0)]),
            new("jamb-2", "A-WIND", "LINE", [new(5929.8, 49973.4, 0), new(5929.8, 50173.4, 0)]),
            new("rect-1", "A-WIND", "LWPOLYLINE", [new(8000, 0, 0), new(9500, 0, 0), new(9500, 200, 0), new(8000, 200, 0)]) { IsClosed = true }
        };
        var blocks = new[] { new CadBlock("WIN_BLK", [], []) };
        var result = CadOpeningExtractor.Extract(
            entities,
            blocks,
            e => e.Layer == "A-DOOR" ? "Doors" : "Windows",
            0,
            900,
            1200);

        Assert.Equal(4, result.Candidates.Count);
        var ins = result.Candidates.Single(c => c.EvidenceKind == "BlockInsert");
        Assert.Equal(600, ins.MeasuredWidthMm);
        Assert.Equal(1100, ins.EvidencedHeightMm);
        Assert.Equal(1200, ins.EvidencedSillMm);
        Assert.True(ins.Insert.FlipFacing);

        var arcDoor = result.Candidates.Single(c => c.EvidenceKind == "DoorArcAndLeaf");
        Assert.Equal(900, arcDoor.MeasuredWidthMm);
        Assert.Equal(OpeningKind.Door, arcDoor.Insert.Kind);

        var jambWin = result.Candidates.Single(c => c.EvidenceKind == "ParallelJambPair");
        Assert.Equal(600, jambWin.MeasuredWidthMm);

        var rectWin = result.Candidates.Single(c => c.EvidenceKind == "ClosedFrameRectangle");
        Assert.Equal(1500, rectWin.MeasuredWidthMm);
    }

    [Fact]
    public void TessellatesArcsAndPolylineBulgesDeterministically()
    {
        var arc = new CadEntity("a1", "A-WALL", "ARC", [new(0, 0, 0)]) { RadiusMm = 1000, StartAngleDeg = 0, EndAngleDeg = 90 };
        var arcSegs = CadCurveTessellator.ExtractSegments(arc);
        Assert.True(arcSegs.Count >= 4);
        Assert.Equal(1000, arcSegs[0].Start.X, 2);
        Assert.Equal(0, arcSegs[0].Start.Y, 2);
        Assert.Equal(0, arcSegs[^1].End.X, 2);
        Assert.Equal(1000, arcSegs[^1].End.Y, 2);

        var bulged = new CadEntity("p1", "A-WALL", "LWPOLYLINE", [new(0, 0, 0), new(1000, 0, 0)]) { VertexBulges = [1.0, 0.0] };
        var bulgeSegs = CadCurveTessellator.ExtractSegments(bulged);
        Assert.True(bulgeSegs.Count >= 4);
        Assert.Contains(bulgeSegs, s => s.End.Y < -400);
    }

    [Fact]
    public async Task HostSelectionConsidersOpeningWidthAndCutViability()
    {
        var solver = new OpeningsAndJoinsSolver();
        // Short 300mm stub closer to opening (dist 2mm) vs viable 2500mm wall (dist 8mm)
        var shortStub = new WallCenterline(new(1000, 0), new(1300, 0), 200, 0);
        var viableWall = new WallCenterline(new(0, 15), new(2500, 15), 200, 0);
        var door = new OpeningInsert("door-wide", OpeningKind.Door, new(1150, 2)) { OrientationDeg = 0, WidthMm = 900 };

        var res = await solver.SolveAsync([shortStub, viableWall], [door], 14, TestContext.Current.CancellationToken);
        var hosted = Assert.Single(res.Openings);
        Assert.Equal(2500, res.Walls.Single(w => w.Id == hosted.WallId).End.X - res.Walls.Single(w => w.Id == hosted.WallId).Start.X);
        Assert.False(hosted.IsAmbiguousHost);

        // Opening wider than any nearby wall becomes unhosted instead of doomed
        var tooWide = new OpeningInsert("door-too-wide", OpeningKind.Door, new(1150, 0)) { OrientationDeg = 0, WidthMm = 900 };
        var noFit = await solver.SolveAsync([shortStub], [tooWide], 50, TestContext.Current.CancellationToken);
        Assert.Empty(noFit.Openings);
        Assert.Single(noFit.UnhostedOpenings);
    }

    private static WallCenterline Wall(double x1, double y1, double x2, double y2) => new(new(x1, y1), new(x2, y2), 200, 0);
}
