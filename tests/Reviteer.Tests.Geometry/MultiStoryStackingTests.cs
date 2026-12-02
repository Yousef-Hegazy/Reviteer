using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Reviteer.Contracts;
using Reviteer.GeometryEngine.Features.MultiStoryStacking;
using Xunit;

namespace Reviteer.Tests.Geometry;

public sealed class MultiStoryStackingTests
{
    private static BoundarySegment[] RectangleEdges(double x, double y, double width, double height) =>
    [
        new(new(x, y), new(x + width, y)),
        new(new(x + width, y), new(x + width, y + height)),
        new(new(x + width, y + height), new(x, y + height)),
        new(new(x, y + height), new(x, y))
    ];

    private static Point2[] RectangleRing(double x, double y, double width, double height) =>
    [
        new(x, y),
        new(x + width, y),
        new(x + width, y + height),
        new(x, y + height)
    ];

    [Fact]
    public async Task AlignsFloorsBySharedBasePointAndResolvesDefaultElevations()
    {
        var solver = new MultiStoryStackingSolver();
        var basement = new FloorStackInput
        {
            LevelId = "lvl-b1",
            LevelName = "Basement",
            Role = FloorRole.Basement,
            BasePoint = new(10_000, 5_000),
            Walls = [new("w1", "lvl-b1", new(10_000, 5_000), new(20_000, 5_000), 200, 3400, WallRole.Exterior)]
        };
        var ground = new FloorStackInput
        {
            LevelId = "lvl-gf",
            LevelName = "Ground",
            Role = FloorRole.Ground,
            BasePoint = new(0, 0),
            Walls = [new("w1", "lvl-gf", new(0, 0), new(10_000, 0), 300, 3600, WallRole.Exterior)],
            Openings = [new("d1", "w1", OpeningKind.Door, new(2_000, 0), 1200, 2200)]
        };
        var first = new FloorStackInput
        {
            LevelId = "lvl-1f",
            LevelName = "First",
            BasePoint = new(-5_000, 8_000),
            RotationDeg = 90,
            Walls = [new("w1", "lvl-1f", new(-5_000, 8_000), new(-5_000, 18_000), 200, 3400, WallRole.Exterior)],
            Openings = [new("win1", "w1", OpeningKind.Window, new(-5_000, 13_000), 1500, 1200, 1000)]
        };

        var result = await solver.StackAsync(
            [first, basement, ground],
            new MultiStoryStackingOptions { AutoGenerateRoofs = false, Parapets = new NajdiParapetOptions { Enabled = false } },
            TestContext.Current.CancellationToken);

        Assert.Equal(["lvl-b1", "lvl-gf", "lvl-1f"], result.Model.Levels.Select(l => l.Id));
        Assert.Equal([-2950.0, 450.0, 4050.0], result.Model.Levels.Select(l => l.ElevationMm));

        // All three walls align onto (0,0) -> (10000,0) after basepoint/rotation normalization.
        Assert.Equal(3, result.Model.Walls.Count);
        Assert.All(result.Model.Walls, w =>
        {
            Assert.Equal(new Point2(0, 0), w.Start);
            Assert.Equal(new Point2(10_000, 0), w.End);
        });

        // Openings remain validly hosted to remapped unique wall IDs.
        Assert.Equal(2, result.Model.Openings.Count);
        Assert.All(result.Model.Openings, o => Assert.Contains(result.Model.Walls, w => w.Id == o.WallId));
        var firstWall = result.Model.Walls.Single(w => w.LevelId == "lvl-1f");
        var firstWindow = result.Model.Openings.Single(o => o.Kind == OpeningKind.Window);
        Assert.Equal(firstWall.Id, firstWindow.WallId);
        Assert.Equal(new Point2(5_000, 0), firstWindow.Position);
    }

    [Fact]
    public async Task AlignsRotatedShiftedFloorByGridIntersectionsAndWarnsOnDeviation()
    {
        var solver = new MultiStoryStackingSolver();
        var ground = new FloorStackInput
        {
            LevelId = "gf",
            LevelName = "Ground",
            ElevationMm = 0,
            Grids =
            [
                new("gA", "A", new(0, -1000), new(0, 12000)),
                new("gB", "B", new(10000, -1000), new(10000, 12000)),
                new("g1", "1", new(-1000, 0), new(12000, 0)),
                new("g2", "2", new(-1000, 8000), new(12000, 8000))
            ],
            Columns = [new("c1", "gf", new(10000, 8000), ColumnShape.Rectangular, 400, 400, 3600)]
        };

        // First floor shifted by (50000, 20000) and rotated 90 degrees CCW, with reversed grid endpoints:
        // (x, y) -> (50000 - y, 20000 + x)
        Point2 RotShift(double x, double y) => new(50000 - y, 20000 + x);
        var first = new FloorStackInput
        {
            LevelId = "1f",
            LevelName = "First",
            ElevationMm = 3600,
            Grids =
            [
                new("gA", "A", RotShift(0, 12000), RotShift(0, -1000)),
                new("gB", "B", RotShift(10000, 12000), RotShift(10000, -1000)),
                new("g1", "1", RotShift(12000, 0), RotShift(-1000, 0)),
                new("g2", "2", RotShift(12000, 8000), RotShift(-1000, 8000))
            ],
            Columns = [new("c1", "1f", RotShift(10000, 8000), ColumnShape.Rectangular, 400, 400, 3400)]
        };

        var result = await solver.StackAsync(
            [ground, first],
            new MultiStoryStackingOptions { AutoGenerateRoofs = false, Parapets = new NajdiParapetOptions { Enabled = false } },
            TestContext.Current.CancellationToken);

        var firstReport = result.AlignmentReports.Single(r => r.LevelId == "1f");
        Assert.Equal(AlignmentMethod.GridIntersection, firstReport.Method);
        Assert.Equal(0, firstReport.ResidualErrorMm);
        Assert.Equal(4, firstReport.MatchedGridCount);
        Assert.Empty(result.Warnings);

        // Unified grids deduplicated across both floors (A, B, 1, 2).
        Assert.Equal(4, result.Model.Grids.Count);
        Assert.All(result.Model.Columns, c => Assert.Equal(new Point2(10000, 8000), c.Position));

        // Perturb one grid intersection by 25mm on 1f to verify tolerance warning.
        var skewedFirst = first with
        {
            Grids = first.Grids.Select(g => g.Name == "2"
                ? g with { Start = new(g.Start.X + 25, g.Start.Y), End = new(g.End.X + 25, g.End.Y) }
                : g).ToArray()
        };
        var skewedResult = await solver.StackAsync(
            [ground, skewedFirst],
            new MultiStoryStackingOptions { GridAlignmentToleranceMm = 10, AutoGenerateRoofs = false, Parapets = new NajdiParapetOptions { Enabled = false } },
            TestContext.Current.CancellationToken);
        Assert.Single(skewedResult.Warnings);
        Assert.True(skewedResult.AlignmentReports.Single(r => r.LevelId == "1f").ResidualErrorMm > 10);
    }

    [Fact]
    public async Task DetectsSlabHoleAndCrossedShaftsAndMergesVerticalShaftsAcrossFloors()
    {
        var solver = new MultiStoryStackingSolver();

        // Ground: slab with an interior elevator hole (4000..6000, 4000..6000) + separate MEP shaft with diagonal X-lines.
        var groundSlabEdges = RectangleEdges(0, 0, 12000, 10000)
            .Concat(RectangleEdges(4000, 4000, 2000, 2000))
            .ToArray();
        var mepShaftWithCross = RectangleEdges(9000, 1000, 1500, 1500)
            .Concat([
                new BoundarySegment(new(9000, 1000), new(10500, 2500)),
                new BoundarySegment(new(10500, 1000), new(9000, 2500))
            ])
            .ToArray();

        var ground = new FloorStackInput
        {
            LevelId = "gf",
            LevelName = "Ground",
            ElevationMm = 0,
            SlabEdges = groundSlabEdges,
            ShaftEdges = mepShaftWithCross
        };

        // First floor: shifted by (20000, 0) with matching elevator shaft footprint, but NO MEP shaft.
        var first = new FloorStackInput
        {
            LevelId = "1f",
            LevelName = "First",
            ElevationMm = 3600,
            BasePoint = new(20000, 0),
            FloorSlabs = [new("s1", "1f", RectangleRing(20000, 0, 12000, 10000), 200)],
            ShaftFootprints = [RectangleRing(24000, 4000, 2000, 2000)]
        };

        // Roof level: also penetrated by the elevator shaft (e.g. overrun/skylight), shifted by (-10000, 0).
        var roof = new FloorStackInput
        {
            LevelId = "rf",
            LevelName = "Roof",
            ElevationMm = 7000,
            BasePoint = new(-10000, 0),
            ShaftFootprints = [RectangleRing(-6000, 4000, 2000, 2000)]
        };

        var result = await solver.StackAsync(
            [ground, first, roof],
            new MultiStoryStackingOptions { Parapets = new NajdiParapetOptions { Enabled = false } },
            TestContext.Current.CancellationToken);

        Assert.Equal(2, result.Model.FloorSlabs.Count);
        Assert.Equal(2, result.Model.ShaftOpenings.Count);

        // Elevator shaft merges across gf (0) -> 1f (3600) -> rf (7000 + 250mm roof slab = 7250mm).
        var elevator = result.Model.ShaftOpenings.Single(s => s.Boundary[0].X == 4000);
        Assert.Equal("gf", elevator.LevelId);
        Assert.Equal(7250, elevator.HeightMm);

        // MEP shaft only exists on Ground (0 -> 3600).
        var mep = result.Model.ShaftOpenings.Single(s => s.Boundary[0].X == 9000);
        Assert.Equal("gf", mep.LevelId);
        Assert.Equal(3600, mep.HeightMm);
        Assert.Equal(4, mep.Boundary.Count);
    }

    [Fact]
    public async Task GeneratesSetbackRoofsAndSteppedNajdiParapetsAcrossStyleTiers()
    {
        var solver = new MultiStoryStackingSolver();
        var ground = new FloorStackInput
        {
            LevelId = "gf",
            LevelName = "Ground",
            ElevationMm = 0,
            FloorSlabs = [new("s-gf", "gf", RectangleRing(0, 0, 14000, 10000), 200)]
        };
        var first = new FloorStackInput
        {
            LevelId = "1f",
            LevelName = "First",
            ElevationMm = 3600,
            // Smaller upper floor leaves a 4000x10000 terrace roof over Ground floor.
            FloorSlabs = [new("s-1f", "1f", RectangleRing(0, 0, 10000, 10000), 200)]
        };
        var roof = new FloorStackInput
        {
            LevelId = "rf",
            LevelName = "Roof",
            ElevationMm = 7000
        };

        // Transitional Najdi: 2-tier stepped parapets (1200mm & 1500mm) + setback terrace roof on 1f.
        var transitional = await solver.StackAsync(
            [ground, first, roof],
            new MultiStoryStackingOptions
            {
                Defaults = new FirmProfileDefaults { ParapetHeightMm = 1200, BoundaryWallThicknessMm = 200 },
                Parapets = new NajdiParapetOptions
                {
                    Enabled = true,
                    Style = NajdiParapetStyle.Transitional,
                    StepHeightMm = 300,
                    BayModuleLengthMm = 1200,
                    InsetToExteriorFace = true
                }
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(2, transitional.Model.Roofs.Count);
        var mainRoof = transitional.Model.Roofs.Single(r => r.LevelId == "rf");
        Assert.Equal(RectangleRing(0, 0, 10000, 10000), mainRoof.Boundary);
        var terraceRoof = transitional.Model.Roofs.Single(r => r.LevelId == "1f");
        Assert.Equal(RectangleRing(10000, 0, 4000, 10000), terraceRoof.Boundary);

        var mainParapets = transitional.Model.Walls.Where(w => w.LevelId == "rf" && w.Role == WallRole.Parapet).ToArray();
        Assert.NotEmpty(mainParapets);
        Assert.All(mainParapets, w =>
        {
            Assert.Equal(200, w.ThicknessMm);
            Assert.InRange(w.Start.X, 100, 9900);
            Assert.InRange(w.Start.Y, 100, 9900);
        });
        Assert.Contains(mainParapets, w => w.HeightMm == 1200);
        Assert.Contains(mainParapets, w => w.HeightMm == 1500);
        Assert.DoesNotContain(mainParapets, w => w.HeightMm == 1800);

        // Traditional Najdi: 3-tier stepped merlons (1200mm, 1500mm, 1800mm).
        var traditional = await solver.StackAsync(
            [ground, first, roof],
            new MultiStoryStackingOptions
            {
                DetectSetbackRoofs = false,
                Parapets = new NajdiParapetOptions
                {
                    Enabled = true,
                    Style = NajdiParapetStyle.Traditional,
                    BaseHeightMm = 1200,
                    StepHeightMm = 300,
                    BayModuleLengthMm = 1200,
                    InsetToExteriorFace = false
                }
            },
            TestContext.Current.CancellationToken);

        var tradSummary = Assert.Single(traditional.ParapetSummaries);
        Assert.Equal(NajdiParapetStyle.Traditional, tradSummary.Style);
        Assert.Equal(1200, tradSummary.BaseHeightMm);
        Assert.Equal(1800, tradSummary.MaxHeightMm);
        Assert.Equal(40_000, tradSummary.TotalLengthMm);
        Assert.Contains(traditional.Model.Walls, w => w.Role == WallRole.Parapet && w.HeightMm == 1800);

        // Contemporary Najdi: flat uniform height (1200mm).
        var contemporary = await solver.StackAsync(
            [ground, first, roof],
            new MultiStoryStackingOptions
            {
                DetectSetbackRoofs = false,
                Parapets = new NajdiParapetOptions
                {
                    Enabled = true,
                    Style = NajdiParapetStyle.Contemporary,
                    BaseHeightMm = 1200
                }
            },
            TestContext.Current.CancellationToken);

        var contempWalls = contemporary.Model.Walls.Where(w => w.Role == WallRole.Parapet).ToArray();
        Assert.Equal(4, contempWalls.Length);
        Assert.All(contempWalls, w => Assert.Equal(1200, w.HeightMm));
    }

    [Fact]
    public async Task SynthesizesRoofLevelIsDeterministicImmutableAndHonorsCancellationAndDi()
    {
        var services = new ServiceCollection();
        services.AddMultiStoryStacking();
        using var provider = services.BuildServiceProvider();
        var solver = provider.GetRequiredService<MultiStoryStackingSolver>();

        var gf = new FloorStackInput
        {
            LevelId = "gf",
            LevelName = "Ground",
            ElevationMm = 0,
            FloorSlabs = [new("s1", "gf", RectangleRing(0, 0, 8000, 8000), 200)]
        };
        var f1 = new FloorStackInput
        {
            LevelId = "1f",
            LevelName = "First",
            ElevationMm = 3600,
            FloorSlabs = [new("s1", "1f", RectangleRing(0, 0, 8000, 8000), 200)]
        };

        var opts = new MultiStoryStackingOptions { SynthesizeRoofLevelIfMissing = true };
        var a = await solver.StackAsync([gf, f1], opts, TestContext.Current.CancellationToken);
        var b = await solver.StackAsync([f1, gf], opts, TestContext.Current.CancellationToken);

        Assert.Equal(JsonSerializer.Serialize(a), JsonSerializer.Serialize(b));
        Assert.Equal(3, a.Model.Levels.Count);
        Assert.Equal(7000, a.Model.Levels[2].ElevationMm);
        Assert.Single(a.Model.Roofs);
        Assert.Equal("level-roof", a.Model.Roofs[0].LevelId);

        Assert.Throws<NotSupportedException>(() => ((IList<BuildingLevel>)a.Model.Levels).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<Point2>)a.Model.Roofs[0].Boundary).Clear());

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => solver.StackAsync([gf], opts, cts.Token));
    }

    [Fact]
    public async Task AlignsShiftedFloorByStairCoreAnchorWhenBoundsDifferAndGridsAreAbsent()
    {
        var solver = new MultiStoryStackingSolver();
        var ground = new FloorStackInput
        {
            LevelId = "gf",
            LevelName = "Ground Floor",
            ElevationMm = 450,
            Role = FloorRole.Ground,
            BasePoint = new Point2(16000, 57000),
            Columns =
            [
                new("c1", "gf", new(4000, 50000), ColumnShape.Rectangular, 400, 400, 3600),
                new("c2", "gf", new(24000, 50000), ColumnShape.Rectangular, 400, 400, 3600),
                new("c3", "gf", new(9000, 62000), ColumnShape.Rectangular, 400, 400, 3600)
            ],
            CadGraph = new RawCadGraph
            {
                Entities = [new CadEntity("gf-core", "TEXT", "TEXT", [new(9346, 62147, 0)], "مصعد")]
            }
        };

        // First floor has a narrower bounding box (BasePoint X=14000 instead of 16000) shifted -24000 in Y.
        var first = new FloorStackInput
        {
            LevelId = "1f",
            LevelName = "First Floor",
            ElevationMm = 4750,
            Role = FloorRole.Typical,
            BasePoint = new Point2(14000, 34000),
            Columns =
            [
                new("c1", "1f", new(4000, 26000), ColumnShape.Rectangular, 400, 400, 3400),
                new("c2", "1f", new(24000, 26000), ColumnShape.Rectangular, 400, 400, 3400),
                new("c3", "1f", new(9000, 38000), ColumnShape.Rectangular, 400, 400, 3400)
            ],
            CadGraph = new RawCadGraph
            {
                Entities = [new CadEntity("1f-core", "TEXT", "TEXT", [new(9346, 38147, 0)], "مصعد")]
            }
        };

        var result = await solver.StackAsync(
            [ground, first],
            new MultiStoryStackingOptions { TargetBasePoint = ground.BasePoint, AutoGenerateRoofs = false, Parapets = new NajdiParapetOptions { Enabled = false } },
            TestContext.Current.CancellationToken);

        var report = result.AlignmentReports.Single(r => r.LevelId == "1f");
        Assert.Equal(AlignmentMethod.StairCore, report.Method);
        Assert.False(report.IsAmbiguous);
        Assert.Equal(0, report.ResidualErrorMm);
        Assert.Equal(4, report.MatchedControlPointCount);
        Assert.Empty(result.Warnings);

        var gfCols = result.Model.Columns.Where(c => c.LevelId == "gf").Select(c => c.Position).ToHashSet();
        var ffCols = result.Model.Columns.Where(c => c.LevelId == "1f").Select(c => c.Position).ToArray();
        Assert.All(ffCols, p => Assert.Contains(p, gfCols));
    }

    [Fact]
    public async Task FlagsAmbiguousAlignmentWhenFallbackBasePointHasNoStructuralOverlap()
    {
        var solver = new MultiStoryStackingSolver();
        var ground = new FloorStackInput
        {
            LevelId = "gf",
            LevelName = "Ground",
            ElevationMm = 0,
            BasePoint = new Point2(0, 0),
            Columns =
            [
                new("c1", "gf", new(0, 0), ColumnShape.Rectangular, 400, 400, 3600),
                new("c2", "gf", new(5000, 0), ColumnShape.Rectangular, 400, 400, 3600)
            ]
        };
        var first = new FloorStackInput
        {
            LevelId = "1f",
            LevelName = "First",
            ElevationMm = 3600,
            BasePoint = new Point2(0, 0),
            Columns =
            [
                new("c1", "1f", new(1500, 1500), ColumnShape.Rectangular, 400, 400, 3400),
                new("c2", "1f", new(6500, 1500), ColumnShape.Rectangular, 400, 400, 3400)
            ]
        };

        var result = await solver.StackAsync(
            [ground, first],
            new MultiStoryStackingOptions { AutoGenerateRoofs = false, Parapets = new NajdiParapetOptions { Enabled = false } },
            TestContext.Current.CancellationToken);

        var report = result.AlignmentReports.Single(r => r.LevelId == "1f");
        Assert.Equal(AlignmentMethod.ExplicitBasePoint, report.Method);
        Assert.True(report.IsAmbiguous);
        Assert.True(report.ResidualErrorMm > 100);
        Assert.NotEmpty(result.Warnings);
    }

    [Fact]
    public async Task PreservesSlabInnerBoundariesAndShaftTopLevelAcrossStoreys()
    {
        var solver = new MultiStoryStackingSolver();
        var outer = RectangleRing(0, 0, 12000, 10000);
        var hole = RectangleRing(4000, 4000, 2000, 2000);

        var ground = new FloorStackInput
        {
            LevelId = "gf",
            LevelName = "Ground",
            ElevationMm = 0,
            Role = FloorRole.Ground,
            SlabEdges = [.. RingEdges(outer), .. RingEdges(hole)]
        };

        var first = new FloorStackInput
        {
            LevelId = "1f",
            LevelName = "First",
            ElevationMm = 3600,
            Role = FloorRole.Typical,
            SlabEdges = [.. RingEdges(outer), .. RingEdges(hole)]
        };

        var result = await solver.StackAsync(
            [ground, first],
            new MultiStoryStackingOptions { AutoGenerateRoofs = false, Parapets = new NajdiParapetOptions { Enabled = false } },
            TestContext.Current.CancellationToken);

        Assert.Equal(2, result.Model.FloorSlabs.Count);
        Assert.All(result.Model.FloorSlabs, s => Assert.Single(s.InnerBoundaries));
        var shaft = Assert.Single(result.Model.ShaftOpenings);
        Assert.Equal("gf", shaft.LevelId);
        Assert.Equal("1f", shaft.TopLevelId);
    }

    private static BoundarySegment[] RingEdges(IReadOnlyList<Point2> ring) =>
        Enumerable.Range(0, ring.Count)
            .Select(i => new BoundarySegment(ring[i], ring[(i + 1) % ring.Count]))
            .ToArray();
}
