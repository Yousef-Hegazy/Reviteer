using Microsoft.Extensions.DependencyInjection;
using Reviteer.Contracts;

namespace Reviteer.GeometryEngine.Features.SingleFloorModel;

public sealed record BoundarySegment(Point2 Start, Point2 End);
public sealed record ColumnFootprint(IReadOnlyList<Point2> Boundary, Point2? Center = null, double? RadiusMm = null, string? SourceLayer = null);
public sealed record SingleFloorInput
{
    public required BuildingLevel Level { get; init; }
    public ProjectInfo ProjectInfo { get; init; } = new();
    public IReadOnlyList<BoundarySegment> SlabEdges { get; init; } = [];
    public IReadOnlyList<BoundarySegment> RoomEdges { get; init; } = [];
    public RawCadGraph? CadGraph { get; init; }
    public IReadOnlyList<string> ColumnLayers { get; init; } = [];
    public IReadOnlyList<ColumnFootprint> ColumnFootprints { get; init; } = [];
    public IReadOnlyList<WallElement> Walls { get; init; } = [];
    public IReadOnlyList<OpeningElement> Openings { get; init; } = [];
    public IReadOnlyList<StairElement> Stairs { get; init; } = [];
    public IReadOnlyList<RoomLabelCandidate> RoomLabels { get; init; } = [];
    public double SlabThicknessMm { get; init; } = 200;
    public double ColumnHeightMm { get; init; } = 3000;
}

public static class SingleFloorModelRegistration
{
    public static IServiceCollection AddSingleFloorModel(this IServiceCollection services) => services.AddSingleton<SingleFloorModelBuilder>();
}

public sealed class SingleFloorModelBuilder
{
    public Task<SemanticBuildingModel> BuildAsync(SingleFloorInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        return Task.Run(() => Build(input, cancellationToken), cancellationToken);
    }

    private static SemanticBuildingModel Build(SingleFloorInput input, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(input.Level);
        if (string.IsNullOrWhiteSpace(input.Level.Id) || !double.IsFinite(input.Level.ElevationMm) ||
            !double.IsFinite(input.SlabThicknessMm) || input.SlabThicknessMm <= 0 ||
            !double.IsFinite(input.ColumnHeightMm) || input.ColumnHeightMm <= 0)
            throw new ArgumentException("A valid level and positive finite dimensions are required.", nameof(input));
        var slabPolys = MultiStoryStacking.PolygonGeometryHelper.PolygonizeWithHoles(
            input.SlabEdges.Select(s => new MultiStoryStacking.BoundarySegment(s.Start, s.End)).ToArray(),
            token);
        var slabs = slabPolys
            .Select((p, i) => new FloorSlab($"slab-{i + 1:D6}", input.Level.Id, Freeze(p.Exterior), input.SlabThicknessMm)
            {
                InnerBoundaries = Freeze(p.Holes.Select(Freeze).ToArray())
            })
            .ToArray();
        var rawRooms = BoundaryPolygonizer.Polygonize(input.RoomEdges, token)
            .Select((p, i) => new RoomElement($"room-{i + 1:D6}", input.Level.Id, string.Empty, Freeze(p))).ToArray();
        var rooms = input.RoomLabels.Count == 0
            ? rawRooms
            : RoomLabelMatcher.Match(rawRooms, input.RoomLabels, token).Rooms.ToArray();
        var footprints = input.CadGraph is null ? input.ColumnFootprints : input.ColumnFootprints.Concat(CadColumnFootprints.Extract(input.CadGraph, input.ColumnLayers, token)).ToArray();
        var columns = ColumnDetector.Detect(footprints, input.Level.Id, input.ColumnHeightMm, token);
        var walls = input.Walls.OrderBy(x => x.Id, StringComparer.Ordinal).ToArray();
        var openings = input.Openings.OrderBy(x => x.Id, StringComparer.Ordinal).ToArray();
        if (walls.Any(x => x.LevelId != input.Level.Id) || walls.Select(x => x.Id).Distinct(StringComparer.Ordinal).Count() != walls.Length ||
            openings.Select(x => x.Id).Distinct(StringComparer.Ordinal).Count() != openings.Length ||
            openings.Any(x => !walls.Any(w => w.Id == x.WallId)))
            throw new ArgumentException("Walls must belong to the level, and openings must reference unique existing walls.", nameof(input));
        return new SemanticBuildingModel
        {
            ProjectInfo = input.ProjectInfo,
            Levels = Freeze<BuildingLevel>([input.Level]),
            Grids = Freeze<GridLine>([]),
            Walls = Freeze(walls),
            Openings = Freeze(openings),
            FloorSlabs = Freeze(slabs),
            Rooms = Freeze(rooms),
            Columns = Freeze(columns),
            Beams = Freeze<BeamElement>([]),
            Stairs = Freeze(input.Stairs.Where(s => s.LevelId == input.Level.Id).OrderBy(s => s.Id, StringComparer.Ordinal)),
            Ramps = Freeze<RampElement>([]),
            Ceilings = Freeze<CeilingElement>([]),
            Roofs = Freeze<RoofElement>([]),
            ShaftOpenings = Freeze<ShaftOpeningElement>([])
        };
    }

    private static System.Collections.ObjectModel.ReadOnlyCollection<T> Freeze<T>(IEnumerable<T> items) =>
        Array.AsReadOnly(items.ToArray());

}
