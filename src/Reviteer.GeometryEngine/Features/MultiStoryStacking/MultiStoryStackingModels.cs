using Microsoft.Extensions.DependencyInjection;
using Reviteer.Contracts;

namespace Reviteer.GeometryEngine.Features.MultiStoryStacking;

public enum FloorRole
{
    Basement,
    Ground,
    Typical,
    Roof,
    Annex
}

public enum AlignmentMethod
{
    Identity,
    ExplicitBasePoint,
    GridIntersection,
    StairCore
}

public enum NajdiParapetStyle
{
    Contemporary,
    Transitional,
    Traditional
}

public sealed record BoundarySegment(Point2 Start, Point2 End);

public sealed record FloorStackInput
{
    public required string LevelId { get; init; }
    public required string LevelName { get; init; }
    public double? ElevationMm { get; init; }
    public FloorRole? Role { get; init; }
    public Point2? BasePoint { get; init; }
    public double RotationDeg { get; init; }
    public IReadOnlyList<GridLine> Grids { get; init; } = [];
    public IReadOnlyList<WallElement> Walls { get; init; } = [];
    public IReadOnlyList<OpeningElement> Openings { get; init; } = [];
    public IReadOnlyList<FloorSlab> FloorSlabs { get; init; } = [];
    public IReadOnlyList<RoomElement> Rooms { get; init; } = [];
    public IReadOnlyList<ColumnElement> Columns { get; init; } = [];
    public IReadOnlyList<BeamElement> Beams { get; init; } = [];
    public IReadOnlyList<StairElement> Stairs { get; init; } = [];
    public IReadOnlyList<RampElement> Ramps { get; init; } = [];
    public IReadOnlyList<CeilingElement> Ceilings { get; init; } = [];
    public IReadOnlyList<RoofElement> Roofs { get; init; } = [];
    public IReadOnlyList<ShaftOpeningElement> ShaftOpenings { get; init; } = [];
    public IReadOnlyList<IReadOnlyList<Point2>> ShaftFootprints { get; init; } = [];
    public IReadOnlyList<BoundarySegment> ShaftEdges { get; init; } = [];
    public IReadOnlyList<IReadOnlyList<Point2>> RoofFootprints { get; init; } = [];
    public IReadOnlyList<BoundarySegment> RoofEdges { get; init; } = [];
    public IReadOnlyList<BoundarySegment> SlabEdges { get; init; } = [];
    public IReadOnlyList<BoundarySegment> ParapetEdges { get; init; } = [];
    public RawCadGraph? CadGraph { get; init; }
    public IReadOnlyList<string> ShaftLayers { get; init; } = [];
    public IReadOnlyList<string> RoofLayers { get; init; } = [];
    public IReadOnlyList<string> GridLayers { get; init; } = [];

    public static FloorStackInput FromModel(BuildingLevel level, SemanticBuildingModel model,
        Point2? basePoint = null, double rotationDeg = 0, FloorRole? role = null)
    {
        ArgumentNullException.ThrowIfNull(level);
        ArgumentNullException.ThrowIfNull(model);
        return new FloorStackInput
        {
            LevelId = level.Id,
            LevelName = level.Name,
            ElevationMm = level.ElevationMm,
            Role = role,
            BasePoint = basePoint,
            RotationDeg = rotationDeg,
            Grids = model.Grids,
            Walls = model.Walls.Where(w => w.LevelId == level.Id).ToArray(),
            Openings = model.Openings,
            FloorSlabs = model.FloorSlabs.Where(s => s.LevelId == level.Id).ToArray(),
            Rooms = model.Rooms.Where(r => r.LevelId == level.Id).ToArray(),
            Columns = model.Columns.Where(c => c.LevelId == level.Id).ToArray(),
            Beams = model.Beams.Where(b => b.LevelId == level.Id).ToArray(),
            Stairs = model.Stairs.Where(s => s.LevelId == level.Id).ToArray(),
            Ramps = model.Ramps.Where(r => r.LevelId == level.Id).ToArray(),
            Ceilings = model.Ceilings.Where(c => c.LevelId == level.Id).ToArray(),
            Roofs = model.Roofs.Where(r => r.LevelId == level.Id).ToArray(),
            ShaftOpenings = model.ShaftOpenings.Where(s => s.LevelId == level.Id).ToArray()
        };
    }
}

public sealed record NajdiParapetOptions
{
    public bool Enabled { get; init; } = true;
    public NajdiParapetStyle Style { get; init; } = NajdiParapetStyle.Transitional;
    public double? BaseHeightMm { get; init; }
    public double StepHeightMm { get; init; } = 300;
    public double? ThicknessMm { get; init; }
    public double BayModuleLengthMm { get; init; } = 1200;
    public double MinSegmentLengthMm { get; init; } = 400;
    public bool InsetToExteriorFace { get; init; } = true;
    public bool IncludeSetbackTerraceParapets { get; init; } = true;
}

public sealed record MultiStoryStackingOptions
{
    public ProjectInfo ProjectInfo { get; init; } = new();
    public FirmProfileDefaults Defaults { get; init; } = new();
    public string? ReferenceLevelId { get; init; }
    public Point2? TargetBasePoint { get; init; }
    public bool AllowGridRotation { get; init; } = true;
    public double GridAlignmentToleranceMm { get; init; } = 10.0;
    public double ShaftOverlapThreshold { get; init; } = 0.5;
    public double MinShaftAreaMm2 { get; init; } = 50_000;
    public bool MergeVerticalShafts { get; init; } = true;
    public bool DetectShaftsFromSlabHoles { get; init; } = true;
    public bool AutoGenerateRoofs { get; init; } = true;
    public bool DetectSetbackRoofs { get; init; } = true;
    public bool SynthesizeRoofLevelIfMissing { get; init; }
    public NajdiParapetOptions Parapets { get; init; } = new();
}

public sealed record FloorAlignmentReport(
    string LevelId,
    AlignmentMethod Method,
    double OffsetXMm,
    double OffsetYMm,
    double RotationDeg,
    double ResidualErrorMm,
    int MatchedGridCount,
    int MatchedControlPointCount = 0,
    bool IsAmbiguous = false,
    string? AlignmentEvidence = null);

public sealed record NajdiParapetSummary(
    string LevelId,
    NajdiParapetStyle Style,
    double BaseHeightMm,
    double MaxHeightMm,
    int SegmentCount,
    double TotalLengthMm);

public sealed record MultiStoryStackingResult(
    SemanticBuildingModel Model,
    IReadOnlyList<FloorAlignmentReport> AlignmentReports,
    IReadOnlyList<NajdiParapetSummary> ParapetSummaries,
    IReadOnlyList<string> Warnings);

public static class MultiStoryStackingRegistration
{
    /// <summary>Registers the multi-story stacking solver in dependency injection.</summary>
    public static IServiceCollection AddMultiStoryStacking(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return services.AddSingleton<MultiStoryStackingSolver>();
    }
}
