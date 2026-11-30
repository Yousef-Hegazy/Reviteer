using Reviteer.Contracts;
using Reviteer.GeometryEngine.Features.WallCenterlines;
using Xunit;

namespace Reviteer.Tests.Geometry;

public sealed class WallCenterlineTests
{
    [Theory]
    [InlineData(100)]
    [InlineData(150)]
    [InlineData(200)]
    [InlineData(300)]
    public async Task FindsStandardWallThickness(double thickness)
    {
        var result = await new WallCenterlineSolver().SolveAsync([Face(0, 0, 1000, 0), Face(1000, thickness, 0, thickness)], cancellationToken: TestContext.Current.CancellationToken);
        var wall = Assert.Single(result);
        Assert.Equal(thickness, wall.ThicknessMm, 6);
        Assert.Equal(new Point2(0, thickness / 2), wall.Start);
        Assert.Equal(new Point2(1000, thickness / 2), wall.End);
        Assert.Equal(0, wall.OrientationDeg, 6);
    }

    [Fact]
    public async Task FindsAngledPartialOverlap()
    {
        var result = await new WallCenterlineSolver().SolveAsync([Face(0, 0, 1000, 1000), Face(0, 200, 800, 1000)], cancellationToken: TestContext.Current.CancellationToken);
        var wall = Assert.Single(result);
        Assert.Equal(Math.Sqrt(20000), wall.ThicknessMm, 6);
        Assert.Equal(45, wall.OrientationDeg, 6);
        Assert.Equal(50, wall.Start.X, 3);
        Assert.Equal(150, wall.Start.Y, 3);
    }

    [Fact]
    public async Task IgnoresCollinearAndNonOverlappingFaces()
    {
        var result = await new WallCenterlineSolver().SolveAsync([Face(0, 0, 1000, 0), Face(500, 0, 1500, 0), Face(1500, 200, 2000, 200)], cancellationToken: TestContext.Current.CancellationToken);
        Assert.Empty(result);
    }

    [Fact]
    public async Task OutputIsIndependentOfInputAndDirection()
    {
        WallFace[] faces = [Face(0, 0, 1000, 0), Face(0, 200, 1000, 200), Face(2000, 0, 3000, 0), Face(2000, 100, 3000, 100)];
        var solver = new WallCenterlineSolver();
        var first = await solver.SolveAsync(faces, cancellationToken: TestContext.Current.CancellationToken);
        var second = await solver.SolveAsync(faces.Reverse().Select(x => new WallFace(x.End, x.Start)).ToArray(), cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(2, first.Count);
        Assert.Equal(first, second);
    }

    [Fact]
    public async Task CoalescesDuplicateAndCollinearOverlappingFacesWithoutMergingGaps()
    {
        WallFace[] faces =
        [
            // Primary wall + duplicate/split faces on top face (similar to Drawing-.dwg)
            Face(0, 0, 1561, 0),
            Face(0, 0, 201.5, 0),
            Face(200, 200, 1561, 200),
            Face(200, 200, 1561.01, 200),
            // Separate collinear wall across a 900mm door opening (must remain distinct)
            Face(2461, 0, 4000, 0),
            Face(2461, 200, 4000, 200),
        ];

        var result = await new WallCenterlineSolver().SolveAsync(faces, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(2, result.Count);
        Assert.Equal(new Point2(200, 100), result[0].Start);
        Assert.Equal(new Point2(1561, 100), result[0].End);
        Assert.Equal(200, result[0].ThicknessMm, 3);
        Assert.Equal(new Point2(2461, 100), result[1].Start);
        Assert.Equal(new Point2(4000, 100), result[1].End);
    }

    [Fact]
    public async Task RejectsOuterFacePairWhenInterveningParallelFaceExists()
    {
        WallFace[] faces =
        [
            // Parallel 200mm wall (y=0..200) plus an end-cap/adjacent face at y=400; must not pair y=0 with y=400 across y=200.
            Face(0, 0, 2000, 0),
            Face(0, 200, 2000, 200),
            Face(0, 400, 200, 400),
        ];

        var result = await new WallCenterlineSolver().SolveAsync(faces, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(2, result.Count);
        Assert.Equal(200, result[0].ThicknessMm, 3);
        Assert.Equal(200, result[1].ThicknessMm, 3);
    }

    [Fact]
    public async Task HonorsCancellation()
    {
        using var source = new CancellationTokenSource();
        await source.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new WallCenterlineSolver().SolveAsync([], cancellationToken: source.Token));
    }

    private static WallFace Face(double x1, double y1, double x2, double y2) => new(new Point2(x1, y1), new Point2(x2, y2));
}
