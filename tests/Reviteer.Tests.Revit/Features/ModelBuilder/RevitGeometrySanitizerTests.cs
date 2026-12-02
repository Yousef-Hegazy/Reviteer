using Reviteer.Contracts;
using Reviteer.RevitBridge.Features.ModelBuilder;
using Xunit;

namespace Reviteer.Tests.Revit.Features.ModelBuilder;

public sealed class RevitGeometrySanitizerTests
{
    private readonly RevitGeometrySanitizer _sanitizer = new();

    [Fact]
    public void ComputesMinimumCurveLengthFromShortCurveTolerance()
    {
        Assert.Equal(0.004, RevitGeometrySanitizer.ComputeMinCurveLengthFeet(0.00256), precision: 6);
        Assert.Equal(0.00625, RevitGeometrySanitizer.ComputeMinCurveLengthFeet(0.005), precision: 6);
    }

    [Fact]
    public void SanitizeLineFlattensZAndRejectsShortNonFiniteAndOutOfBoundsSegments()
    {
        var valid = _sanitizer.SanitizeLine(new(0, 0), new(5000, 0), targetElevationFeet: 12.5, "wall-1");
        Assert.True(valid.IsValid);
        Assert.Equal(12.5, valid.Start.Z);
        Assert.Equal(12.5, valid.End.Z);

        var shortLine = _sanitizer.SanitizeLine(new(0, 0), new(1.0, 0), targetElevationFeet: 0.0, "wall-short");
        Assert.False(shortLine.IsValid);
        Assert.Equal(GeometrySanitizationFailure.ShortCurve, shortLine.Reason);

        var nanLine = _sanitizer.SanitizeLine(new(double.NaN, 0), new(5000, 0), 0.0, "wall-nan");
        Assert.False(nanLine.IsValid);
        Assert.Equal(GeometrySanitizationFailure.NonFiniteCoordinates, nanLine.Reason);

        var infLine = _sanitizer.SanitizeLine(new(0, 0), new(double.PositiveInfinity, 0), 0.0, "wall-inf");
        Assert.False(infLine.IsValid);
        Assert.Equal(GeometrySanitizationFailure.NonFiniteCoordinates, infLine.Reason);

        // 20,000,000 mm = ~65,616 ft > 52,800 ft (10 miles)
        var farLine = _sanitizer.SanitizeLine(new(20_000_000, 0), new(20_005_000, 0), 0.0, "wall-far");
        Assert.False(farLine.IsValid);
        Assert.Equal(GeometrySanitizationFailure.OutOfBounds, farLine.Reason);
    }

    [Fact]
    public void SanitizePolygonLoopPrunesShortAndCollinearVerticesIncludingClosingEdge()
    {
        var messyRect = new Point2[]
        {
            new(0, 0),
            new(0.5, 0),        // sub-tolerance edge -> pruned
            new(2500, 0),       // collinear redundant midpoint -> pruned
            new(5000, 0),
            new(5000, 4000),
            new(2500, 4000),    // collinear redundant midpoint -> pruned
            new(0, 4000),
            new(0, 0.2)         // closing edge < tolerance -> pruned
        };

        var result = _sanitizer.SanitizePolygonLoop(messyRect, targetElevationFeet: 0.0, "floor-1");

        Assert.True(result.IsValid);
        Assert.Equal(4, result.Vertices.Count);
        Assert.All(result.Vertices, v => Assert.Equal(0.0, v.Z));
        Assert.True(result.AreaSqFeet > 200);
    }

    [Fact]
    public void SanitizePolygonLoopRejectsDegenerateAndSelfIntersectingLoops()
    {
        var tooFew = _sanitizer.SanitizePolygonLoop([new(0, 0), new(1000, 0), new(0.2, 0)], 0.0, "floor-2");
        Assert.False(tooFew.IsValid);
        Assert.Equal(GeometrySanitizationFailure.DegenerateLoop, tooFew.Reason);

        var collinearFlat = _sanitizer.SanitizePolygonLoop([new(0, 0), new(2000, 0), new(4000, 0)], 0.0, "floor-flat");
        Assert.False(collinearFlat.IsValid);
        Assert.Equal(GeometrySanitizationFailure.DegenerateLoop, collinearFlat.Reason);

        // Bowtie self-intersection
        var bowtie = _sanitizer.SanitizePolygonLoop(
            [new(0, 0), new(4000, 4000), new(4000, 0), new(0, 4000)],
            0.0,
            "floor-bowtie");
        Assert.False(bowtie.IsValid);
        Assert.Equal(GeometrySanitizationFailure.SelfIntersectingLoop, bowtie.Reason);
    }

    [Fact]
    public void SanitizeFloorLoopsSkipsBadInnerOpeningWhilePreservingValidOuterSlab()
    {
        var outer = new Point2[] { new(0, 0), new(10000, 0), new(10000, 8000), new(0, 8000) };
        var validHole = new Point2[] { new(1000, 1000), new(3000, 1000), new(3000, 3000), new(1000, 3000) };
        var badBowtieHole = new Point2[] { new(4000, 4000), new(6000, 6000), new(6000, 4000), new(4000, 6000) };
        var degenerateHole = new Point2[] { new(0, 0), new(0.5, 0), new(0, 0.5) };

        var result = _sanitizer.SanitizeFloorLoops(outer, [validHole, badBowtieHole, degenerateHole], "floor-slab");

        Assert.True(result.IsValid);
        Assert.Equal(4, result.OuterLoop.Vertices.Count);
        Assert.Single(result.InnerOpenings);
        Assert.Equal(2, result.Warnings.Count);
    }

    [Fact]
    public void TryRegisterWallSkipsExactReversedAndCollinearDuplicateWallsWhileAllowingMultiStoryAndSequential()
    {
        var accepted = new List<WallSegmentRecord>();

        Assert.True(_sanitizer.TryRegisterWall("w1", new(0, 0, 0), new(20, 0, 0), 0, 10, accepted, out _));

        // Exact & reversed duplicates on same level
        Assert.False(_sanitizer.TryRegisterWall("w2-exact", new(0, 0, 0), new(20, 0, 0), 0, 10, accepted, out var dupWarn));
        Assert.Contains("Duplicate/overlapping", dupWarn);
        Assert.False(_sanitizer.TryRegisterWall("w3-rev", new(20, 0, 0), new(0, 0, 0), 0, 10, accepted, out _));

        // Near-duplicate within tolerance & collinear sub-segment
        Assert.False(_sanitizer.TryRegisterWall("w4-jitter", new(0.002, 0.002, 0), new(20.002, 0.002, 0), 0, 10, accepted, out _));
        Assert.False(_sanitizer.TryRegisterWall("w5-sub", new(5, 0, 0), new(15, 0, 0), 0, 10, accepted, out _));

        // Sequential collinear continuation & second-story stacked wall MUST be allowed
        Assert.True(_sanitizer.TryRegisterWall("w6-cont", new(20, 0, 0), new(35, 0, 0), 0, 10, accepted, out _));
        Assert.True(_sanitizer.TryRegisterWall("w7-level2", new(0, 0, 10), new(20, 0, 10), 10, 20, accepted, out _));
        Assert.Equal(3, accepted.Count);
        // A tiny previously accepted stub must not cause a much longer overlapping wall to be dropped.
        var stubAccepted = new List<WallSegmentRecord>();
        Assert.True(_sanitizer.TryRegisterWall("w-stub", new(0, 0, 0), new(0.05, 0, 0), 0, 10, stubAccepted, out _));
        Assert.True(_sanitizer.TryRegisterWall("w-long", new(0, 0, 0), new(5.0, 0, 0), 0, 10, stubAccepted, out _));
    }

    [Fact]
    public void SanitizeOpeningPlacementProjectsClampsInwardRejectsOversizedAndClampsSillHeight()
    {
        // Host wall from (0,0) to (10,0) ft, height 10 ft
        var oversized = _sanitizer.SanitizeOpeningPlacement(
            new(1500, 0), 3500, 0, 0, 0, 10, 0, 10, "door-wide");
        Assert.False(oversized.IsValid);
        Assert.Equal(GeometrySanitizationFailure.OpeningExceedsHostWall, oversized.Reason);

        // Opening near start corner & off centerline with excessive sill height
        var clamped = _sanitizer.SanitizeOpeningPlacement(
            new(50, 200), 900, 3500, 0, 0, 10, 0, 10, "win-1");
        Assert.True(clamped.IsValid);
        Assert.True(clamped.WasClampedAlongWall);
        Assert.True(clamped.WasSillClamped);
        Assert.Equal(0.0, clamped.ProjectedYFeet, precision: 6);
        Assert.True(clamped.ProjectedXFeet >= RevitGeometrySanitizer.MillimetresToFeet(450));
        Assert.True(clamped.SillHeightFeet < 10.0);
        Assert.True(clamped.SillHeightFeet >= 0.0);
    }

    [Fact]
    public void SanitizeFloorLoopsNormalizesOuterCcwAndInnerCwWinding()
    {
        // Clockwise outer + counter-clockwise inner hole
        var cwOuter = new Point2[] { new(0, 0), new(0, 8000), new(10000, 8000), new(10000, 0) };
        var ccwHole = new Point2[] { new(2000, 2000), new(4000, 2000), new(4000, 4000), new(2000, 4000) };

        var result = _sanitizer.SanitizeFloorLoops(cwOuter, [ccwHole], "floor-winding");
        Assert.True(result.IsValid);
        Assert.Single(result.InnerOpenings);

        static double SignedArea(IReadOnlyList<SanitizedPoint3Feet> pts)
        {
            var sum = 0.0;
            for (var i = 0; i < pts.Count; i++)
            {
                var a = pts[i];
                var b = pts[(i + 1) % pts.Count];
                sum += (a.X * b.Y) - (b.X * a.Y);
            }
            return 0.5 * sum;
        }

        Assert.True(SignedArea(result.OuterLoop.Vertices) > 0);
        Assert.True(SignedArea(result.InnerOpenings[0].Vertices) < 0);
    }
}
