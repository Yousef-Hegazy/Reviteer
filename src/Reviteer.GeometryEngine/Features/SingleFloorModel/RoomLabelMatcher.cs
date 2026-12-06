using System.Text.RegularExpressions;
using NetTopologySuite.Geometries;
using NetTopologySuite.Index.Strtree;
using Reviteer.Contracts;

namespace Reviteer.GeometryEngine.Features.SingleFloorModel;

public sealed record RoomLabelCandidate(
    string Id,
    string Text,
    string? OriginalText,
    Point2 Position,
    string Layer,
    string SourceKind,
    string? TagName = null,
    string? RoleHint = null,
    string? LevelId = null);

public enum RoomLabelMatchStatus
{
    Matched,
    OutsideRoomBoundary,
    AmbiguousRoomBoundary,
    DuplicateRoomLabel
}

public static class RoomLabelReasonCodes
{
    public const string Matched = "MATCHED";
    public const string OutsideRoomBoundary = "OUTSIDE_ROOM_BOUNDARY";
    public const string AmbiguousRoomLabel = "AMBIGUOUS_ROOM_LABEL";
    public const string DuplicateRoomLabel = "DUPLICATE_ROOM_LABEL";
}

public sealed record RoomLabelMatchResult(
    string CandidateId,
    RoomLabelMatchStatus Status,
    string ReasonCode,
    string? MatchedRoomId,
    string? AssignedRole,
    string Detail);

public sealed record RoomLabelMatchSummary(
    IReadOnlyList<RoomElement> Rooms,
    IReadOnlyList<RoomLabelMatchResult> Results);

public static partial class RoomLabelMatcher
{
    [GeneratedRegex(@"^(?:[A-Za-z]{1,2}-?)?\d{1,4}[A-Za-z]?$", RegexOptions.CultureInvariant)]
    private static partial Regex RoomNumberPattern();

    private static readonly HashSet<string> NumberTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "NUMBER", "NO", "NUM", "ROOM_NUMBER", "ROOM_NO", "RM_NO", "RM_NUM", "ROOMNUMBER", "رقم"
    };

    private static readonly HashSet<string> NameTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "NAME", "ROOM_NAME", "ROOMNAME", "RM_NAME", "TITLE", "LABEL", "ITEM", "اسم"
    };

    public static RoomLabelMatchSummary Match(
        IReadOnlyList<RoomElement> rooms,
        IReadOnlyList<RoomLabelCandidate> candidates,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rooms);
        ArgumentNullException.ThrowIfNull(candidates);

        if (candidates.Count == 0)
        {
            return new RoomLabelMatchSummary(rooms, []);
        }

        var factory = new GeometryFactory();
        var polygons = rooms.Select(room => (Room: room, Polygon: BuildPolygon(factory, room.Boundary))).ToArray();
        var roomIndex = new STRtree<int>();
        for (var r = 0; r < polygons.Length; r++)
            if (polygons[r].Polygon is { } polygon) roomIndex.Insert(polygon.EnvelopeInternal, r);
        roomIndex.Build();

        var orderedCandidates = candidates
            .Where(c => !string.IsNullOrWhiteSpace(c.Text))
            .OrderBy(c => c.Id, StringComparer.Ordinal)
            .ToArray();

        var resultsById = new Dictionary<string, RoomLabelMatchResult>(StringComparer.Ordinal);
        var byRoom = new Dictionary<string, List<RoomLabelCandidate>>(StringComparer.Ordinal);

        // Check exact spatial+text duplicates across room label candidates on the same level first.
        var duplicateCoordinateIds = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < orderedCandidates.Length; i++)
        {
            for (var j = i + 1; j < orderedCandidates.Length; j++)
            {
                var a = orderedCandidates[i];
                var b = orderedCandidates[j];
                var sameLevel = (a.LevelId is null && b.LevelId is null)
                    || string.Equals(a.LevelId, b.LevelId, StringComparison.Ordinal);
                if (sameLevel &&
                    string.Equals(a.Text.Trim(), b.Text.Trim(), StringComparison.OrdinalIgnoreCase) &&
                    Math.Abs(a.Position.X - b.Position.X) <= 1.0 &&
                    Math.Abs(a.Position.Y - b.Position.Y) <= 1.0)
                {
                    duplicateCoordinateIds.Add(a.Id);
                    duplicateCoordinateIds.Add(b.Id);
                }
            }
        }

        foreach (var candidate in orderedCandidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!double.IsFinite(candidate.Position.X) || !double.IsFinite(candidate.Position.Y))
            {
                resultsById[candidate.Id] = new(
                    candidate.Id,
                    RoomLabelMatchStatus.OutsideRoomBoundary,
                    RoomLabelReasonCodes.OutsideRoomBoundary,
                    null,
                    null,
                    "Label coordinates are non-finite.");
                continue;
            }

            var pt = factory.CreatePoint(new Coordinate(candidate.Position.X, candidate.Position.Y));
            var hits = roomIndex.Query(new Envelope(pt.Coordinate)).ToArray();
            Array.Sort(hits);
            var containingRooms = hits
                .Select(r => polygons[r])
                .Where(entry =>
                    (candidate.LevelId is null || string.Equals(entry.Room.LevelId, candidate.LevelId, StringComparison.Ordinal)) &&
                    entry.Polygon!.Covers(pt))
                .Select(entry => entry.Room)
                .ToArray();

            if (containingRooms.Length == 0)
            {
                resultsById[candidate.Id] = new(
                    candidate.Id,
                    RoomLabelMatchStatus.OutsideRoomBoundary,
                    RoomLabelReasonCodes.OutsideRoomBoundary,
                    null,
                    null,
                    "Label is outside all confirmed room boundaries.");
                continue;
            }

            if (containingRooms.Length > 1)
            {
                resultsById[candidate.Id] = new(
                    candidate.Id,
                    RoomLabelMatchStatus.AmbiguousRoomBoundary,
                    RoomLabelReasonCodes.AmbiguousRoomLabel,
                    null,
                    null,
                    $"Label falls inside {containingRooms.Length} overlapping room boundaries.");
                continue;
            }

            var roomId = containingRooms[0].Id;
            if (!byRoom.TryGetValue(roomId, out var bucket))
            {
                bucket = [];
                byRoom[roomId] = bucket;
            }
            bucket.Add(candidate);
        }

        var updatedRooms = new List<RoomElement>(rooms.Count);
        var assignedNumbers = new Dictionary<string, List<(string RoomId, RoomLabelCandidate Candidate)>>(StringComparer.OrdinalIgnoreCase);

        foreach (var room in rooms)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!byRoom.TryGetValue(room.Id, out var bucket) || bucket.Count == 0)
            {
                updatedRooms.Add(room);
                continue;
            }

            var classified = ClassifyBucket(bucket);
            var names = classified.Where(x => x.Role == "Name").Select(x => x.Candidate).ToArray();
            var numbers = classified.Where(x => x.Role == "Number").Select(x => x.Candidate).ToArray();

            var resolvedName = room.Name;
            var resolvedNumber = room.Number;
            var sourceTextId = room.SourceTextId;

            if (names.Length == 1)
            {
                var c = names[0];
                resolvedName = c.Text.Trim();
                sourceTextId ??= c.Id;
                var isCoordDup = duplicateCoordinateIds.Contains(c.Id);
                resultsById[c.Id] = isCoordDup
                    ? new(c.Id, RoomLabelMatchStatus.DuplicateRoomLabel, RoomLabelReasonCodes.DuplicateRoomLabel, room.Id, "Name",
                        $"Duplicate label '{resolvedName}' at same coordinates inside room '{room.Id}'.")
                    : new(c.Id, RoomLabelMatchStatus.Matched, RoomLabelReasonCodes.Matched, room.Id, "Name",
                        $"Matched room name '{resolvedName}' inside '{room.Id}'.");
            }
            else if (names.Length > 1)
            {
                var distinctNames = names.Select(n => n.Text.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                if (distinctNames.Length == 1)
                {
                    resolvedName = distinctNames[0];
                    sourceTextId ??= names[0].Id;
                    foreach (var c in names)
                    {
                        resultsById[c.Id] = new(c.Id, RoomLabelMatchStatus.DuplicateRoomLabel, RoomLabelReasonCodes.DuplicateRoomLabel, room.Id, "Name",
                            $"Duplicate room name '{resolvedName}' inside room '{room.Id}'.");
                    }
                }
                else
                {
                    foreach (var c in names)
                    {
                        resultsById[c.Id] = new(c.Id, RoomLabelMatchStatus.AmbiguousRoomBoundary, RoomLabelReasonCodes.AmbiguousRoomLabel, null, "Name",
                            $"Conflicting room name candidates ({string.Join(", ", distinctNames)}) inside room '{room.Id}'.");
                    }
                }
            }

            if (numbers.Length == 1)
            {
                var c = numbers[0];
                resolvedNumber = c.Text.Trim();
                sourceTextId ??= c.Id;
                if (!assignedNumbers.TryGetValue(resolvedNumber, out var numList))
                {
                    numList = [];
                    assignedNumbers[resolvedNumber] = numList;
                }
                numList.Add((room.Id, c));
                resultsById[c.Id] = new(c.Id, RoomLabelMatchStatus.Matched, RoomLabelReasonCodes.Matched, room.Id, "Number",
                    $"Matched room number '{resolvedNumber}' inside '{room.Id}'.");
            }
            else if (numbers.Length > 1)
            {
                var distinctNums = numbers.Select(n => n.Text.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                if (distinctNums.Length == 1)
                {
                    resolvedNumber = distinctNums[0];
                    sourceTextId ??= numbers[0].Id;
                    foreach (var c in numbers)
                    {
                        resultsById[c.Id] = new(c.Id, RoomLabelMatchStatus.DuplicateRoomLabel, RoomLabelReasonCodes.DuplicateRoomLabel, room.Id, "Number",
                            $"Duplicate room number '{resolvedNumber}' inside room '{room.Id}'.");
                    }
                }
                else
                {
                    foreach (var c in numbers)
                    {
                        resultsById[c.Id] = new(c.Id, RoomLabelMatchStatus.AmbiguousRoomBoundary, RoomLabelReasonCodes.AmbiguousRoomLabel, null, "Number",
                            $"Conflicting room number candidates ({string.Join(", ", distinctNums)}) inside room '{room.Id}'.");
                    }
                }
            }

            updatedRooms.Add(room with { Name = resolvedName, Number = resolvedNumber, SourceTextId = sourceTextId });
        }

        // Flag duplicate room numbers assigned across different rooms.
        foreach (var (num, entries) in assignedNumbers)
        {
            if (entries.Select(e => e.RoomId).Distinct(StringComparer.Ordinal).Count() <= 1) continue;
            foreach (var (roomId, candidate) in entries)
            {
                resultsById[candidate.Id] = new(
                    candidate.Id,
                    RoomLabelMatchStatus.DuplicateRoomLabel,
                    RoomLabelReasonCodes.DuplicateRoomLabel,
                    roomId,
                    "Number",
                    $"Duplicate room number '{num}' appears in multiple rooms.");
            }
        }

        var orderedResults = orderedCandidates
            .Where(c => resultsById.ContainsKey(c.Id))
            .Select(c => resultsById[c.Id])
            .ToArray();

        return new RoomLabelMatchSummary(updatedRooms, orderedResults);
    }

    private static List<(RoomLabelCandidate Candidate, string Role)> ClassifyBucket(List<RoomLabelCandidate> bucket)
    {
        var result = new List<(RoomLabelCandidate Candidate, string Role)>(bucket.Count);
        var explicitRoles = bucket.Select(c => ExplicitRole(c)).ToArray();
        var hasNonNumericName = bucket.Any(c => !RoomNumberPattern().IsMatch(c.Text.Trim()));

        for (var i = 0; i < bucket.Count; i++)
        {
            var c = bucket[i];
            var role = explicitRoles[i];
            if (role is null)
            {
                role = bucket.Count > 1 && hasNonNumericName && RoomNumberPattern().IsMatch(c.Text.Trim())
                    ? "Number"
                    : "Name";
            }
            result.Add((c, role));
        }

        return result;
    }

    private static string? ExplicitRole(RoomLabelCandidate candidate)
    {
        if (string.Equals(candidate.RoleHint, "Number", StringComparison.OrdinalIgnoreCase)) return "Number";
        if (string.Equals(candidate.RoleHint, "Name", StringComparison.OrdinalIgnoreCase)) return "Name";
        if (!string.IsNullOrWhiteSpace(candidate.TagName))
        {
            if (NumberTags.Contains(candidate.TagName.Trim())) return "Number";
            if (NameTags.Contains(candidate.TagName.Trim())) return "Name";
        }
        return null;
    }

    private static Polygon? BuildPolygon(GeometryFactory factory, IReadOnlyList<Point2> boundary)
    {
        if (boundary.Count < 3) return null;
        var coords = new Coordinate[boundary.Count + 1];
        for (var i = 0; i < boundary.Count; i++)
        {
            coords[i] = new Coordinate(boundary[i].X, boundary[i].Y);
        }
        coords[^1] = new Coordinate(boundary[0].X, boundary[0].Y);
        var ring = factory.CreateLinearRing(coords);
        return ring.IsValid ? factory.CreatePolygon(ring) : null;
    }
}
