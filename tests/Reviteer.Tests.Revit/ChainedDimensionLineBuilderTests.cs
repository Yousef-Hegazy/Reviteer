using Microsoft.Extensions.DependencyInjection;
using Reviteer.Contracts;
using Reviteer.RevitBridge.Features.AnnotationPrototype;
using Xunit;

namespace Reviteer.Tests.Revit;

public sealed class ChainedDimensionLineBuilderTests
{
    [Fact]
    public void AddAnnotationPrototypeRegistersCoreServices()
    {
        var services = new ServiceCollection();
        services.AddAnnotationPrototype(o =>
        {
            o.FirstChainOffsetMm = 1500.0;
            o.ChainTierSpacingMm = 900.0;
            o.TagPaddingMm = 150.0;
        });

        using var provider = services.BuildServiceProvider();

        var options = provider.GetRequiredService<AnnotationPrototypeOptions>();
        Assert.Equal(1500.0, options.FirstChainOffsetMm);
        Assert.Equal(900.0, options.ChainTierSpacingMm);
        Assert.Equal(150.0, options.TagPaddingMm);
        Assert.NotNull(provider.GetRequiredService<IChainedDimensionLineBuilder>());
        Assert.NotNull(provider.GetRequiredService<ICollisionCheckedTagPlacer>());
    }

    [Fact]
    public void BuildChainSortsCandidatesDeterministicallyRegardlessOfInputOrder()
    {
        var builder = new ChainedDimensionLineBuilder(new AnnotationPrototypeOptions());

        var candidatesA = new DimensionReferenceCandidate[]
        {
            new("grid-C", DimensionTargetKind.Grid, new Point2(9000, 1200)),
            new("open-1", DimensionTargetKind.OpeningCenter, new Point2(4200, 500)),
            new("grid-A", DimensionTargetKind.Grid, new Point2(0, 0)),
            new("wall-2", DimensionTargetKind.WallCenterline, new Point2(4200, 800)),
            new("grid-B", DimensionTargetKind.Grid, new Point2(4500, 200))
        };

        var candidatesB = candidatesA.Reverse().ToArray();

        var planA = builder.BuildChain(new DimensionChainRequest(
            ChainId: "south-main",
            Side: DimensionSide.South,
            ElevationMm: 0.0,
            LineOriginMm: new Point2(0, 0),
            LineDirectionMm: new Point2(1, 0),
            OffsetFromOriginMm: 1200.0,
            Candidates: candidatesA));

        var planB = builder.BuildChain(new DimensionChainRequest(
            ChainId: "south-main",
            Side: DimensionSide.South,
            ElevationMm: 0.0,
            LineOriginMm: new Point2(0, 0),
            LineDirectionMm: new Point2(1, 0),
            OffsetFromOriginMm: 1200.0,
            Candidates: candidatesB));

        Assert.Equal(
            planA.OrderedReferences.Select(r => r.ReferenceKey),
            planB.OrderedReferences.Select(r => r.ReferenceKey));

        // Note: open-1 (4200) and wall-2 (4200) share station 4200 -> deduplicated to WallCenterline (higher kind order? WallCenterline=2, OpeningCenter=3 -> WallCenterline sorts first!).
        Assert.Equal(["grid-A", "wall-2", "grid-B", "grid-C"], planA.OrderedReferences.Select(r => r.ReferenceKey));
        Assert.Equal(1, planA.DeduplicatedCount);
        Assert.Equal(3, planA.Segments.Count);
        Assert.Equal(4200.0, planA.Segments[0].LengthMm, 6);
        Assert.Equal(300.0, planA.Segments[1].LengthMm, 6);
        Assert.Equal(4500.0, planA.Segments[2].LengthMm, 6);
        Assert.Equal(-1200.0, planA.LineStartMm.Y, 6);
        Assert.Equal(-1200.0, planA.LineEndMm.Y, 6);
        Assert.Equal(0.0, planA.LineStartMm.X, 6);
        Assert.Equal(9000.0, planA.LineEndMm.X, 6);
    }

    [Fact]
    public void BuildChainDeduplicatesDuplicateKeysAndSubThresholdStations()
    {
        var builder = new ChainedDimensionLineBuilder(new AnnotationPrototypeOptions
        {
            MinSegmentLengthMm = 25.0
        });

        var candidates = new DimensionReferenceCandidate[]
        {
            new("ref-1", DimensionTargetKind.WallFace, new Point2(1000, 0)),
            new("ref-1", DimensionTargetKind.WallFace, new Point2(1000, 500)),
            new("ref-2", DimensionTargetKind.WallFace, new Point2(1020, 0)), // 20mm < 25mm threshold
            new("ref-3", DimensionTargetKind.WallFace, new Point2(3500, 0))
        };

        var plan = builder.BuildChain(new DimensionChainRequest(
            ChainId: "dedup-test",
            Side: DimensionSide.North,
            ElevationMm: 3200.0,
            LineOriginMm: new Point2(0, 5000),
            LineDirectionMm: new Point2(1, 0),
            OffsetFromOriginMm: 1000.0,
            Candidates: candidates));

        Assert.Equal(2, plan.DeduplicatedCount);
        Assert.Equal(["ref-1", "ref-3"], plan.OrderedReferences.Select(r => r.ReferenceKey));
        var segment = Assert.Single(plan.Segments);
        Assert.Equal(2500.0, segment.LengthMm, 6);
        Assert.Equal(6000.0, plan.LineStartMm.Y, 6);
        Assert.Equal(3200.0, plan.ElevationMm, 6);
    }

    [Fact]
    public void BuildChainReturnsEmptySegmentsWhenFewerThanTwoDistinctReferencesRemain()
    {
        var builder = new ChainedDimensionLineBuilder(new AnnotationPrototypeOptions());

        var plan = builder.BuildChain(new DimensionChainRequest(
            ChainId: "single-ref",
            Side: DimensionSide.East,
            ElevationMm: 0.0,
            LineOriginMm: new Point2(5000, 0),
            LineDirectionMm: new Point2(0, 1),
            OffsetFromOriginMm: 1200.0,
            Candidates:
            [
                new("wall-a", DimensionTargetKind.WallCenterline, new Point2(0, 2000)),
                new("wall-b", DimensionTargetKind.WallCenterline, new Point2(100, 2003))
            ]));

        Assert.Single(plan.OrderedReferences);
        Assert.Empty(plan.Segments);
        Assert.Equal(1, plan.DeduplicatedCount);
    }

    [Fact]
    public void BuildTieredExteriorChainsSeparatesDetailGridAndOverallTiersWithoutOverlap()
    {
        var builder = new ChainedDimensionLineBuilder(new AnnotationPrototypeOptions
        {
            FirstChainOffsetMm = 1000.0,
            ChainTierSpacingMm = 750.0
        });

        var bounds = new BoundingBox2D(0, 0, 12000, 8000);
        var candidates = new DimensionReferenceCandidate[]
        {
            new("g-x1", DimensionTargetKind.Grid, new Point2(0, 0)),
            new("g-x2", DimensionTargetKind.Grid, new Point2(6000, 0)),
            new("g-x3", DimensionTargetKind.Grid, new Point2(12000, 0)),
            new("w-1", DimensionTargetKind.WallFace, new Point2(0, 0)),
            new("o-1", DimensionTargetKind.OpeningCenter, new Point2(3000, 0)),
            new("w-2", DimensionTargetKind.WallFace, new Point2(12000, 0)),
            new("g-y1", DimensionTargetKind.Grid, new Point2(0, 0)),
            new("g-y2", DimensionTargetKind.Grid, new Point2(0, 8000)),
            new("o-y1", DimensionTargetKind.OpeningCenter, new Point2(0, 4000))
        };

        var chains = builder.BuildTieredExteriorChains(candidates, bounds, elevationMm: 3000.0);

        var southDetail = chains.Single(c => c.ChainId == "south-detail");
        var southGrid = chains.Single(c => c.ChainId == "south-grid");
        var southOverall = chains.Single(c => c.ChainId == "south-overall");

        Assert.Equal(-1000.0, southDetail.LineStartMm.Y, 6);
        Assert.Equal(-1750.0, southGrid.LineStartMm.Y, 6);
        Assert.Equal(-2500.0, southOverall.LineStartMm.Y, 6);
        Assert.Equal(12000.0, Assert.Single(southOverall.Segments).LengthMm, 6);

        var eastGrid = chains.Single(c => c.ChainId == "east-grid");
        Assert.Equal(13750.0, eastGrid.LineStartMm.X, 6);
        Assert.Equal(3000.0, eastGrid.ElevationMm, 6);
    }

    [Fact]
    public void RevitUnitConversionRoundTripsMillimetersAndFeet()
    {
        const double mm = 3048.0;
        var feet = RevitUnitConversion.MillimetersToFeet(mm);
        Assert.Equal(10.0, feet, 9);
        Assert.Equal(mm, RevitUnitConversion.FeetToMillimeters(feet), 9);
    }
}
