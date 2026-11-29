#if REVIT_API_AVAILABLE
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Microsoft.Extensions.Logging;
using Reviteer.Contracts;

namespace Reviteer.RevitBridge.Features.AnnotationPrototype;

/// <summary>
/// Live Revit API adapter translating pure <see cref="PlannedDimensionChain"/> and
/// <see cref="TagPlacementResult"/> plans into Revit <see cref="Dimension"/>,
/// <see cref="IndependentTag"/>, and <see cref="RoomTag"/> elements.
/// </summary>
public sealed partial class RevitAnnotationAdapter
{
    private readonly ILogger<RevitAnnotationAdapter> _logger;

    public RevitAnnotationAdapter(ILogger<RevitAnnotationAdapter> logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        _logger = logger;
    }

    /// <summary>
    /// Converts plan coordinates (in mm) and elevation (in mm) into a Revit <see cref="XYZ"/> in internal feet.
    /// </summary>
    public static XYZ ToRevitXyz(Point2 pointMm, double elevationMm = 0.0)
    {
        ArgumentNullException.ThrowIfNull(pointMm);
        return new XYZ(
            RevitUnitConversion.MillimetersToFeet(pointMm.X),
            RevitUnitConversion.MillimetersToFeet(pointMm.Y),
            RevitUnitConversion.MillimetersToFeet(elevationMm));
    }

    /// <summary>
    /// Extracts a <see cref="DimensionReferenceCandidate"/> from a Revit <see cref="Grid"/> element
    /// together with its native <see cref="Reference"/>.
    /// </summary>
    public static (DimensionReferenceCandidate Candidate, Reference NativeReference)? TryCreateGridCandidate(Grid grid)
    {
        ArgumentNullException.ThrowIfNull(grid);

        if (grid.Curve is not Line line)
        {
            return null;
        }

        var midpoint = line.Evaluate(0.5, normalized: true);
        var pointMm = new Point2(
            RevitUnitConversion.FeetToMillimeters(midpoint.X),
            RevitUnitConversion.FeetToMillimeters(midpoint.Y));

        var reference = new Reference(grid);
        var key = $"grid:{grid.Id.Value}";
        var candidate = new DimensionReferenceCandidate(
            ReferenceKey: key,
            Kind: DimensionTargetKind.Grid,
            PointMm: pointMm,
            NativeElementId: grid.Id.Value);

        return (candidate, reference);
    }

    /// <summary>
    /// Extracts a wall-centerline <see cref="DimensionReferenceCandidate"/> from a Revit <see cref="Wall"/> element.
    /// </summary>
    public static (DimensionReferenceCandidate Candidate, Reference NativeReference)? TryCreateWallCenterlineCandidate(Wall wall)
    {
        ArgumentNullException.ThrowIfNull(wall);

        if (wall.Location is not LocationCurve locationCurve || locationCurve.Curve is not Line line)
        {
            return null;
        }

        var midpoint = line.Evaluate(0.5, normalized: true);
        var pointMm = new Point2(
            RevitUnitConversion.FeetToMillimeters(midpoint.X),
            RevitUnitConversion.FeetToMillimeters(midpoint.Y));

        var reference = new Reference(wall);
        var key = $"wall:{wall.Id.Value}";
        var candidate = new DimensionReferenceCandidate(
            ReferenceKey: key,
            Kind: DimensionTargetKind.WallCenterline,
            PointMm: pointMm,
            NativeElementId: wall.Id.Value);

        return (candidate, reference);
    }

    /// <summary>
    /// Creates a chained Revit <see cref="Dimension"/> along <paramref name="chain"/> using
    /// resolved native <see cref="Reference"/> objects. Must be invoked inside an active Revit transaction.
    /// </summary>
    public Dimension? CreateChainedDimension(
        Document document,
        View view,
        PlannedDimensionChain chain,
        IReadOnlyDictionary<string, Reference> referenceMap,
        DimensionType? dimensionType = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(chain);
        ArgumentNullException.ThrowIfNull(referenceMap);

        if (chain.OrderedReferences.Count < 2 || chain.Segments.Count == 0)
        {
            LogInsufficientReferences(_logger, chain.ChainId, chain.OrderedReferences.Count);
            return null;
        }

        var references = new ReferenceArray();
        var resolvedCount = 0;

        foreach (var candidate in chain.OrderedReferences)
        {
            if (referenceMap.TryGetValue(candidate.ReferenceKey, out var nativeRef))
            {
                references.Append(nativeRef);
                resolvedCount++;
            }
        }

        if (resolvedCount < 2)
        {
            LogInsufficientReferences(_logger, chain.ChainId, resolvedCount);
            return null;
        }

        var start = ToRevitXyz(chain.LineStartMm, chain.ElevationMm);
        var end = ToRevitXyz(chain.LineEndMm, chain.ElevationMm);
        if (start.IsAlmostEqualTo(end))
        {
            LogDegenerateChain(_logger, chain.ChainId);
            return null;
        }

        var dimensionLine = Line.CreateBound(start, end);
        var dimension = dimensionType is null
            ? document.Create.NewDimension(view, dimensionLine, references)
            : document.Create.NewDimension(view, dimensionLine, references, dimensionType);

        LogDimensionCreated(_logger, chain.ChainId, resolvedCount);
        return dimension;
    }

    /// <summary>
    /// Places a Revit <see cref="IndependentTag"/> using precomputed collision-checked coordinates.
    /// Must be invoked inside an active Revit transaction.
    /// </summary>
    public IndependentTag CreateElementTag(
        Document document,
        View view,
        Reference referenceToTag,
        ElementId tagTypeId,
        TagPlacementResult placement,
        double elevationMm = 0.0,
        TagOrientation orientation = TagOrientation.Horizontal)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(referenceToTag);
        ArgumentNullException.ThrowIfNull(placement);

        var headXyz = ToRevitXyz(placement.PlacedCenterMm, elevationMm);
        var tag = IndependentTag.Create(
            document,
            tagTypeId,
            view.Id,
            referenceToTag,
            placement.NeedsLeader,
            orientation,
            headXyz);

        LogTagCreated(_logger, placement.TargetId, placement.NeedsLeader);
        return tag;
    }

    /// <summary>
    /// Places a Revit <see cref="RoomTag"/> using precomputed collision-checked coordinates.
    /// Must be invoked inside an active Revit transaction.
    /// </summary>
    public RoomTag CreateRoomTag(
        Document document,
        View view,
        ElementId roomId,
        TagPlacementResult placement,
        double elevationMm = 0.0)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(placement);

        var headUv = new UV(
            RevitUnitConversion.MillimetersToFeet(placement.PlacedCenterMm.X),
            RevitUnitConversion.MillimetersToFeet(placement.PlacedCenterMm.Y));

        var roomTag = document.Create.NewRoomTag(new LinkElementId(roomId), headUv, view.Id);
        if (placement.WasDisplaced)
        {
            roomTag.HasLeader = placement.NeedsLeader;
            roomTag.TagHeadPosition = ToRevitXyz(placement.PlacedCenterMm, elevationMm);
        }

        LogTagCreated(_logger, placement.TargetId, placement.NeedsLeader);
        return roomTag;
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Skipped dimension chain {ChainId}: only {ReferenceCount} resolved references.")]
    private static partial void LogInsufficientReferences(ILogger logger, string chainId, int referenceCount);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Skipped dimension chain {ChainId}: start and end points are coincident.")]
    private static partial void LogDegenerateChain(ILogger logger, string chainId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Created Revit chained dimension {ChainId} with {ReferenceCount} references.")]
    private static partial void LogDimensionCreated(ILogger logger, string chainId, int referenceCount);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Placed Revit tag for {TargetId} (NeedsLeader={NeedsLeader}).")]
    private static partial void LogTagCreated(ILogger logger, string targetId, bool needsLeader);
}
#endif
