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
    private static WallCenterline Wall(double x1, double y1, double x2, double y2) => new(new(x1, y1), new(x2, y2), 200, 0);
}
