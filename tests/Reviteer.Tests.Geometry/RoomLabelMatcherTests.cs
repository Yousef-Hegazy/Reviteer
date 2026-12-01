using Reviteer.Contracts;
using Reviteer.GeometryEngine.Features.SingleFloorModel;
using Xunit;

namespace Reviteer.Tests.Geometry;

public sealed class RoomLabelMatcherTests
{
    private static readonly Point2[] RoomA = [new(0, 0), new(4000, 0), new(4000, 4000), new(0, 4000)];
    private static readonly Point2[] RoomB = [new(5000, 0), new(9000, 0), new(9000, 4000), new(5000, 4000)];

    [Fact]
    public void MatchesNameAndNumberStrictlyWithinConfirmedRoomBoundaries()
    {
        var rooms = new RoomElement[]
        {
            new("room-1", "L1", string.Empty, RoomA),
            new("room-2", "L1", string.Empty, RoomB)
        };
        var candidates = new RoomLabelCandidate[]
        {
            new("t-name", "مجلس", "مجلس", new(2000, 2000), "A-ROOM", "TEXT"),
            new("t-num", "101", "101", new(2000, 1500), "A-ROOM", "ATTRIB", TagName: "ROOM_NUMBER"),
            new("t-out", "External Patio", "External Patio", new(4500, 2000), "A-ROOM", "TEXT")
        };

        var summary = RoomLabelMatcher.Match(rooms, candidates, TestContext.Current.CancellationToken);

        Assert.Equal("مجلس", summary.Rooms[0].Name);
        Assert.Equal("101", summary.Rooms[0].Number);
        Assert.Equal(string.Empty, summary.Rooms[1].Name);
        Assert.Equal(RoomLabelMatchStatus.Matched, summary.Results.Single(r => r.CandidateId == "t-name").Status);
        Assert.Equal(RoomLabelMatchStatus.Matched, summary.Results.Single(r => r.CandidateId == "t-num").Status);
        var outside = summary.Results.Single(r => r.CandidateId == "t-out");
        Assert.Equal(RoomLabelMatchStatus.OutsideRoomBoundary, outside.Status);
        Assert.Equal(RoomLabelReasonCodes.OutsideRoomBoundary, outside.ReasonCode);
        Assert.Null(outside.MatchedRoomId);
    }

    [Fact]
    public void FlagsDuplicateAndAmbiguousRoomLabelsForReview()
    {
        var rooms = new RoomElement[]
        {
            new("room-1", "L1", string.Empty, RoomA),
            new("room-2", "L1", string.Empty, RoomB),
            new("room-overlap", "L1", string.Empty, [new(3500, 0), new(5500, 0), new(5500, 4000), new(3500, 4000)])
        };
        var candidates = new RoomLabelCandidate[]
        {
            // Duplicate identical labels in room-1
            new("dup-1", "Bedroom", "Bedroom", new(1000, 1000), "A-ROOM", "TEXT"),
            new("dup-2", "Bedroom", "Bedroom", new(1500, 1000), "A-ROOM", "TEXT"),
            // Conflicting names in room-2 -> ambiguous
            new("amb-1", "Kitchen", "Kitchen", new(7000, 1000), "A-ROOM", "TEXT"),
            new("amb-2", "Dining", "Dining", new(7500, 1500), "A-ROOM", "TEXT"),
            // Falls in overlap of room-1 and room-overlap -> ambiguous
            new("ovl-1", "Hall", "Hall", new(3800, 2000), "A-ROOM", "TEXT")
        };

        var summary = RoomLabelMatcher.Match(rooms, candidates, TestContext.Current.CancellationToken);

        Assert.All(["dup-1", "dup-2"], id =>
            Assert.Equal(RoomLabelReasonCodes.DuplicateRoomLabel, summary.Results.Single(r => r.CandidateId == id).ReasonCode));
        Assert.All(["amb-1", "amb-2", "ovl-1"], id =>
            Assert.Equal(RoomLabelReasonCodes.AmbiguousRoomLabel, summary.Results.Single(r => r.CandidateId == id).ReasonCode));
        Assert.Equal(string.Empty, summary.Rooms[1].Name);
    }
}
