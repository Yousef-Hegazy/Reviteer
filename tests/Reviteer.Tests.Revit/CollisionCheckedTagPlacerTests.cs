using Reviteer.Contracts;
using Reviteer.RevitBridge.Features.AnnotationPrototype;
using Xunit;

namespace Reviteer.Tests.Revit;

public sealed class CollisionCheckedTagPlacerTests
{
    [Fact]
    public void PlaceTagsKeepsUnobstructedTagAtAnchorWithoutLeader()
    {
        var placer = new CollisionCheckedTagPlacer(new AnnotationPrototypeOptions());

        var results = placer.PlaceTags(
        [
            new TagPlacementRequest(
                TargetId: "room-101",
                Kind: TagTargetKind.Room,
                AnchorPointMm: new Point2(4000, 3000),
                EstimatedWidthMm: 900,
                EstimatedHeightMm: 450)
        ]);

        var result = Assert.Single(results);
        Assert.Equal("room-101", result.TargetId);
        Assert.Equal(4000.0, result.PlacedCenterMm.X, 6);
        Assert.Equal(3000.0, result.PlacedCenterMm.Y, 6);
        Assert.False(result.WasDisplaced);
        Assert.False(result.NeedsLeader);
        Assert.False(result.HasUnresolvedOverlap);
        Assert.Equal(0, result.CandidateAttemptIndex);
    }

    [Fact]
    public void PlaceTagsResolvesCollidingClusterWithNonOverlappingPaddedBounds()
    {
        const double paddingMm = 120.0;
        var placer = new CollisionCheckedTagPlacer(new AnnotationPrototypeOptions
        {
            TagPaddingMm = paddingMm,
            RadialStepMm = 250.0,
            MaxSearchRings = 10,
            LeaderThresholdMm = 150.0
        });

        var sharedAnchor = new Point2(5000, 5000);
        var requests = Enumerable.Range(1, 6)
            .Select(i => new TagPlacementRequest(
                TargetId: $"door-{i:D2}",
                Kind: TagTargetKind.Door,
                AnchorPointMm: sharedAnchor,
                EstimatedWidthMm: 500,
                EstimatedHeightMm: 300))
            .ToArray();

        var results = placer.PlaceTags(requests);

        Assert.Equal(6, results.Count);
        Assert.All(results, r => Assert.False(r.HasUnresolvedOverlap));
        Assert.False(results[0].WasDisplaced);
        Assert.False(results[0].NeedsLeader);
        Assert.All(results.Skip(1), r =>
        {
            Assert.True(r.WasDisplaced);
            Assert.True(r.NeedsLeader);
        });

        for (var i = 0; i < results.Count; i++)
        {
            for (var j = i + 1; j < results.Count; j++)
            {
                Assert.False(
                    results[i].PlacedBoundsMm.Intersects(results[j].PlacedBoundsMm, paddingMm),
                    $"Tags {results[i].TargetId} and {results[j].TargetId} violated padding clearance.");
            }
        }
    }

    [Fact]
    public void PlaceTagsAvoidsStaticObstacles()
    {
        const double paddingMm = 100.0;
        var placer = new CollisionCheckedTagPlacer(new AnnotationPrototypeOptions
        {
            TagPaddingMm = paddingMm,
            RadialStepMm = 300.0,
            MaxSearchRings = 8
        });

        var obstacle = new TagPlacementObstacle(
            ObstacleId: "dim-chain-north",
            BoundsMm: new BoundingBox2D(3500, 2700, 6500, 3300));

        var results = placer.PlaceTags(
            requests:
            [
                new TagPlacementRequest(
                    TargetId: "win-01",
                    Kind: TagTargetKind.Window,
                    AnchorPointMm: new Point2(5000, 3000),
                    EstimatedWidthMm: 450,
                    EstimatedHeightMm: 250)
            ],
            staticObstacles: [obstacle]);

        var placed = Assert.Single(results);
        Assert.False(placed.HasUnresolvedOverlap);
        Assert.True(placed.WasDisplaced);
        Assert.True(placed.NeedsLeader);
        Assert.False(placed.PlacedBoundsMm.Intersects(obstacle.BoundsMm, paddingMm));
    }

    [Fact]
    public void PlaceTagsPrefersInteriorOfHostBoundsBeforeEscapingOutside()
    {
        var placer = new CollisionCheckedTagPlacer(new AnnotationPrototypeOptions
        {
            TagPaddingMm = 50.0,
            RadialStepMm = 300.0,
            MaxSearchRings = 8
        });

        var roomBounds = new BoundingBox2D(0, 0, 4000, 4000);
        var centerColumnObstacle = new TagPlacementObstacle(
            ObstacleId: "col-center",
            BoundsMm: new BoundingBox2D(1700, 1700, 2300, 2300));

        var results = placer.PlaceTags(
            requests:
            [
                new TagPlacementRequest(
                    TargetId: "room-majlis",
                    Kind: TagTargetKind.Room,
                    AnchorPointMm: new Point2(2000, 2000),
                    EstimatedWidthMm: 800,
                    EstimatedHeightMm: 400,
                    HostBoundsMm: roomBounds)
            ],
            staticObstacles: [centerColumnObstacle]);

        var placed = Assert.Single(results);
        Assert.False(placed.HasUnresolvedOverlap);
        Assert.True(placed.WasDisplaced);
        Assert.True(roomBounds.Contains(placed.PlacedCenterMm));
    }

    [Fact]
    public void PlaceTagsFallsBackToMinimumOverlapWhenSearchSpaceIsExhausted()
    {
        var placer = new CollisionCheckedTagPlacer(new AnnotationPrototypeOptions
        {
            TagPaddingMm = 50.0,
            RadialStepMm = 200.0,
            MaxSearchRings = 1
        });

        var hugeObstacle = new TagPlacementObstacle(
            ObstacleId: "dense-core",
            BoundsMm: new BoundingBox2D(0, 0, 10000, 10000));

        var results = placer.PlaceTags(
            requests:
            [
                new TagPlacementRequest(
                    TargetId: "wall-core",
                    Kind: TagTargetKind.Wall,
                    AnchorPointMm: new Point2(5000, 5000),
                    EstimatedWidthMm: 600,
                    EstimatedHeightMm: 300)
            ],
            staticObstacles: [hugeObstacle]);

        var placed = Assert.Single(results);
        Assert.True(placed.HasUnresolvedOverlap);
    }

    [Fact]
    public void PlaceTagsRespectsPriorityAndProducesOrderInvariantResults()
    {
        var placer = new CollisionCheckedTagPlacer(new AnnotationPrototypeOptions
        {
            TagPaddingMm = 80.0,
            RadialStepMm = 250.0,
            MaxSearchRings = 6
        });

        var room = new TagPlacementRequest(
            TargetId: "room-01",
            Kind: TagTargetKind.Room,
            AnchorPointMm: new Point2(3000, 3000),
            EstimatedWidthMm: 700,
            EstimatedHeightMm: 350,
            Priority: 10);

        var door = new TagPlacementRequest(
            TargetId: "door-01",
            Kind: TagTargetKind.Door,
            AnchorPointMm: new Point2(3000, 3000),
            EstimatedWidthMm: 400,
            EstimatedHeightMm: 250,
            Priority: 1);

        var orderA = placer.PlaceTags([room, door]);
        var orderB = placer.PlaceTags([door, room]);

        var roomResultA = orderA.Single(r => r.TargetId == "room-01");
        var roomResultB = orderB.Single(r => r.TargetId == "room-01");
        var doorResultA = orderA.Single(r => r.TargetId == "door-01");
        var doorResultB = orderB.Single(r => r.TargetId == "door-01");

        // Higher-priority room keeps the exact anchor regardless of input order.
        Assert.False(roomResultA.WasDisplaced);
        Assert.Equal(roomResultA.PlacedCenterMm, roomResultB.PlacedCenterMm);
        Assert.True(doorResultA.WasDisplaced);
        Assert.Equal(doorResultA.PlacedCenterMm, doorResultB.PlacedCenterMm);
    }
}
