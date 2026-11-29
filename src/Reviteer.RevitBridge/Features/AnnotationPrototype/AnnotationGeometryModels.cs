using Reviteer.Contracts;

namespace Reviteer.RevitBridge.Features.AnnotationPrototype;

/// <summary>
/// Unit conversion helpers between CAD/Reviteer millimeters and Revit internal decimal feet.
/// </summary>
public static class RevitUnitConversion
{
    /// <summary>
    /// Exact international foot-to-millimeter factor used internally by Revit.
    /// </summary>
    public const double MillimetersPerFoot = 304.8;

    /// <summary>
    /// Converts a length from millimeters to Revit internal feet.
    /// </summary>
    public static double MillimetersToFeet(double millimeters)
        => millimeters / MillimetersPerFoot;

    /// <summary>
    /// Converts a length from Revit internal feet to millimeters.
    /// </summary>
    public static double FeetToMillimeters(double feet)
        => feet * MillimetersPerFoot;
}

/// <summary>
/// Axis-aligned 2D bounding box in plan millimeters.
/// </summary>
public readonly record struct BoundingBox2D(double MinX, double MinY, double MaxX, double MaxY)
{
    /// <summary>
    /// Gets the box width along X (in mm).
    /// </summary>
    public double Width => Math.Max(0, MaxX - MinX);

    /// <summary>
    /// Gets the box height along Y (in mm).
    /// </summary>
    public double Height => Math.Max(0, MaxY - MinY);

    /// <summary>
    /// Gets the geometric center point (in mm).
    /// </summary>
    public Point2 Center => new((MinX + MaxX) * 0.5, (MinY + MaxY) * 0.5);

    /// <summary>
    /// Creates an axis-aligned bounding box centered at <paramref name="center"/>.
    /// </summary>
    public static BoundingBox2D FromCenterSize(Point2 center, double widthMm, double heightMm)
    {
        ArgumentNullException.ThrowIfNull(center);
        if (!double.IsFinite(widthMm) || widthMm < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(widthMm), widthMm, "Width must be finite and non-negative.");
        }

        if (!double.IsFinite(heightMm) || heightMm < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(heightMm), heightMm, "Height must be finite and non-negative.");
        }

        var halfW = widthMm * 0.5;
        var halfH = heightMm * 0.5;
        return new BoundingBox2D(center.X - halfW, center.Y - halfH, center.X + halfW, center.Y + halfH);
    }

    /// <summary>
    /// Computes the minimal bounding box enclosing all <paramref name="points"/>.
    /// </summary>
    public static BoundingBox2D FromPoints(IReadOnlyList<Point2> points)
    {
        ArgumentNullException.ThrowIfNull(points);
        if (points.Count == 0)
        {
            throw new ArgumentException("At least one point is required to compute a bounding box.", nameof(points));
        }

        var minX = double.PositiveInfinity;
        var minY = double.PositiveInfinity;
        var maxX = double.NegativeInfinity;
        var maxY = double.NegativeInfinity;

        foreach (var pt in points)
        {
            if (pt.X < minX) minX = pt.X;
            if (pt.Y < minY) minY = pt.Y;
            if (pt.X > maxX) maxX = pt.X;
            if (pt.Y > maxY) maxY = pt.Y;
        }

        return new BoundingBox2D(minX, minY, maxX, maxY);
    }

    /// <summary>
    /// Returns a copy expanded uniformly on all four sides by <paramref name="marginMm"/>.
    /// </summary>
    public BoundingBox2D Expand(double marginMm)
        => new(MinX - marginMm, MinY - marginMm, MaxX + marginMm, MaxY + marginMm);

    /// <summary>
    /// Returns whether this box contains <paramref name="point"/> (inclusive).
    /// </summary>
    public bool Contains(Point2 point)
    {
        ArgumentNullException.ThrowIfNull(point);
        return point.X >= MinX && point.X <= MaxX && point.Y >= MinY && point.Y <= MaxY;
    }

    /// <summary>
    /// Returns whether this box strictly overlaps <paramref name="other"/> (with optional tolerance).
    /// Touching edges are not treated as overlaps unless <paramref name="toleranceMm"/> is positive.
    /// </summary>
    public bool Intersects(BoundingBox2D other, double toleranceMm = 0.0)
        => MinX < other.MaxX + toleranceMm
        && MaxX + toleranceMm > other.MinX
        && MinY < other.MaxY + toleranceMm
        && MaxY + toleranceMm > other.MinY;

    /// <summary>
    /// Returns the overlapping area (in mm²) between this box and <paramref name="other"/>.
    /// </summary>
    public double OverlapArea(BoundingBox2D other)
    {
        var overlapX = Math.Min(MaxX, other.MaxX) - Math.Max(MinX, other.MinX);
        if (overlapX <= 0)
        {
            return 0.0;
        }

        var overlapY = Math.Min(MaxY, other.MaxY) - Math.Max(MinY, other.MinY);
        return overlapY <= 0 ? 0.0 : overlapX * overlapY;
    }
}

/// <summary>
/// Cardinal side or custom orientation for a chained dimension line.
/// </summary>
public enum DimensionSide
{
    South = 0,
    East = 1,
    North = 2,
    West = 3,
    Custom = 4
}

/// <summary>
/// Semantic target category for a dimension reference candidate.
/// </summary>
public enum DimensionTargetKind
{
    Grid = 0,
    WallFace = 1,
    WallCenterline = 2,
    OpeningCenter = 3,
    OpeningEdge = 4
}

/// <summary>
/// Revit-agnostic candidate reference point to project onto a chained dimension line.
/// </summary>
public sealed record DimensionReferenceCandidate(
    string ReferenceKey,
    DimensionTargetKind Kind,
    Point2 PointMm,
    long? NativeElementId = null,
    string? StableRepresentation = null);

/// <summary>
/// Request describing a single chained dimension line and its candidate references.
/// </summary>
public sealed record DimensionChainRequest(
    string ChainId,
    DimensionSide Side,
    double ElevationMm,
    Point2 LineOriginMm,
    Point2 LineDirectionMm,
    double OffsetFromOriginMm,
    IReadOnlyList<DimensionReferenceCandidate> Candidates,
    Point2? OutwardNormalMm = null);

/// <summary>
/// Single contiguous interval between two ordered references along a chained dimension line.
/// </summary>
public sealed record OrderedDimensionSegment(
    string StartReferenceKey,
    string EndReferenceKey,
    double StartStationMm,
    double EndStationMm,
    double LengthMm,
    Point2 StartPointOnLineMm,
    Point2 EndPointOnLineMm);

/// <summary>
/// Deterministic chained dimension plan ready for Revit <c>ReferenceArray</c> creation or unit verification.
/// </summary>
public sealed record PlannedDimensionChain(
    string ChainId,
    DimensionSide Side,
    double ElevationMm,
    Point2 LineStartMm,
    Point2 LineEndMm,
    Point2 LineDirectionMm,
    IReadOnlyList<DimensionReferenceCandidate> OrderedReferences,
    IReadOnlyList<OrderedDimensionSegment> Segments,
    int DeduplicatedCount);

/// <summary>
/// Semantic category of an element receiving an annotation tag.
/// </summary>
public enum TagTargetKind
{
    Room = 0,
    Door = 1,
    Window = 2,
    Wall = 3
}

/// <summary>
/// Request to place a tag around <paramref name="AnchorPointMm"/> without overlapping obstacles or other tags.
/// </summary>
public sealed record TagPlacementRequest(
    string TargetId,
    TagTargetKind Kind,
    Point2 AnchorPointMm,
    double EstimatedWidthMm,
    double EstimatedHeightMm,
    double ElevationMm = 0.0,
    BoundingBox2D? HostBoundsMm = null,
    int Priority = 0);

/// <summary>
/// Static pre-existing obstacle (e.g. dimension line box, wall core, or titleblock margin)
/// that placed tags must avoid.
/// </summary>
public sealed record TagPlacementObstacle(
    string ObstacleId,
    BoundingBox2D BoundsMm);

/// <summary>
/// Deterministic result of collision-checked tag placement.
/// </summary>
public sealed record TagPlacementResult(
    string TargetId,
    TagTargetKind Kind,
    Point2 AnchorPointMm,
    Point2 PlacedCenterMm,
    BoundingBox2D PlacedBoundsMm,
    bool WasDisplaced,
    bool NeedsLeader,
    bool HasUnresolvedOverlap,
    int CandidateAttemptIndex);
