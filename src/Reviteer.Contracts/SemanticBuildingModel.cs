using System.Text.Json.Serialization;

namespace Reviteer.Contracts;

[JsonConverter(typeof(JsonStringEnumConverter<WallRole>))]
public enum WallRole { Exterior, Interior, Parapet, Boundary, Curtain }
[JsonConverter(typeof(JsonStringEnumConverter<OpeningUsage>))]
public enum OpeningUsage { Standard, MainEntrance, WetArea, FloorToCeiling }
[JsonConverter(typeof(JsonStringEnumConverter<ColumnShape>))]
public enum ColumnShape { Rectangular, Circular }
[JsonConverter(typeof(JsonStringEnumConverter<OpeningKind>))]
public enum OpeningKind { Door, Window }
[JsonConverter(typeof(JsonStringEnumConverter<HeightSourceTier>))]
public enum HeightSourceTier { Extracted, ProfileDefault, LevelBinding }
[JsonConverter(typeof(JsonStringEnumConverter<CadTextDisposition>))]
public enum CadTextDisposition { ReferenceOnly, ExportTextNote, RoomLabel, Ignore, HeightAnnotation }
[JsonConverter(typeof(JsonStringEnumConverter<TextHorizontalJustification>))]
public enum TextHorizontalJustification { Left, Center, Right }
[JsonConverter(typeof(JsonStringEnumConverter<TextVerticalJustification>))]
public enum TextVerticalJustification { Top, Middle, Bottom }

public sealed record TitleblockMetadata(string? ProjectName = null, string? ProjectNumber = null, string? Client = null, string? DrawingNumber = null);
public sealed record ProjectInfo
{
    public string Name { get; init; } = string.Empty;
    public double TrueNorthAngleDeg { get; init; }
    public TitleblockMetadata? TitleblockMetadata { get; init; }
    public Point3? SharedOriginMm { get; init; }
    public Point3? ProjectBasePointMm { get; init; }
    public CadTransformSpec? ReferenceTransform { get; init; }
    public IReadOnlyList<CoordinateControlPoint>? ControlPoints { get; init; }
}
public sealed record BuildingLevel(string Id, string Name, double ElevationMm);
public sealed record GridLine(string Id, string Name, Point2 Start, Point2 End);
public sealed record WallElement(string Id, string LevelId, Point2 Start, Point2 End, double ThicknessMm, double HeightMm, WallRole Role = WallRole.Interior)
{
    public string? TypeName { get; init; }
    public string? SourceTypeName { get; init; }
    public string? SourceEntityId { get; init; }
    public string? TopLevelId { get; init; }
    public HeightSourceTier HeightSource { get; init; } = HeightSourceTier.ProfileDefault;
    public string? SourceLayer { get; init; }
}
public sealed record OpeningElement(string Id, string WallId, OpeningKind Kind, Point2 Position, double WidthMm, double HeightMm, double SillHeightMm = 0, OpeningUsage Usage = OpeningUsage.Standard)
{
    public string? FamilyName { get; init; }
    public HeightSourceTier HeightSource { get; init; } = HeightSourceTier.ProfileDefault;
    public string? LevelId { get; init; }
    public string? SourceEntityId { get; init; }
    public IReadOnlyList<string>? SourceEntityIds { get; init; }
    public double? OrientationDeg { get; init; }
    public bool? FlipHand { get; init; }
    public bool? FlipFacing { get; init; }
}
public sealed record FloorSlab(string Id, string LevelId, IReadOnlyList<Point2> Boundary, double ThicknessMm, double HeightOffsetMm = 0, bool IsWetArea = false)
{
    public string? FamilyName { get; init; }
    public IReadOnlyList<IReadOnlyList<Point2>> InnerBoundaries { get; init; } = [];
}
public sealed record RoomElement(string Id, string LevelId, string Name, IReadOnlyList<Point2> Boundary)
{
    public string? Number { get; init; }
    public string? SourceTextId { get; init; }
}
public sealed record TextNoteElement(
    string Id,
    string LevelId,
    string Text,
    Point2 Position,
    double RotationDeg = 0,
    double HeightMm = 250,
    TextHorizontalJustification HorizontalAlignment = TextHorizontalJustification.Left,
    TextVerticalJustification VerticalAlignment = TextVerticalJustification.Bottom)
{
    public string? OriginalText { get; init; }
    public string? SourceEntityId { get; init; }
    public string? SourceLayer { get; init; }
    public string? SourceKind { get; init; }
    public string? FontName { get; init; }
}
public sealed record ColumnElement(string Id, string LevelId, Point2 Position, ColumnShape Shape, double WidthMm, double DepthMm, double HeightMm, double RotationDeg = 0)
{
    public string? FamilyName { get; init; }
    public string? TopLevelId { get; init; }
    public HeightSourceTier HeightSource { get; init; } = HeightSourceTier.ProfileDefault;
    public string? SourceLayer { get; init; }
}
public sealed record BeamElement(string Id, string LevelId, Point3 Start, Point3 End, double WidthMm, double DepthMm);
public sealed record StairRunSpec(Point2 Start, Point2 End, double WidthMm, int RiserCount, double BaseElevationOffsetMm = 0);
public sealed record StairLandingSpec(IReadOnlyList<Point2> Boundary, double ElevationOffsetMm = 0, double ThicknessMm = 200);
public sealed record StairElement(string Id, string LevelId, IReadOnlyList<Point2> Boundary, double WidthMm, double RiserHeightMm, double TreadDepthMm, int RiserCount)
{
    public string? TopLevelId { get; init; }
    public double BaseOffsetMm { get; init; }
    public double TopOffsetMm { get; init; }
    public string? FamilyName { get; init; }
    public string? SourceLayer { get; init; }
    public IReadOnlyList<StairRunSpec> Runs { get; init; } = [];
    public IReadOnlyList<StairLandingSpec> Landings { get; init; } = [];
    public IReadOnlyList<string> SourceEntityIds { get; init; } = [];
    public IReadOnlyList<string> MissingInputs { get; init; } = [];
}
public sealed record RampElement(string Id, string LevelId, IReadOnlyList<Point2> Boundary, double RiseMm, double ThicknessMm);
public sealed record CeilingElement(string Id, string LevelId, IReadOnlyList<Point2> Boundary, double HeightMm, double ThicknessMm);
public sealed record RoofElement(string Id, string LevelId, IReadOnlyList<Point2> Boundary, double ThicknessMm, double SlopePercent)
{
    public double HeightOffsetMm { get; init; }
    public string? FamilyName { get; init; }
    public IReadOnlyList<IReadOnlyList<Point2>> InnerBoundaries { get; init; } = [];
    public bool HasConfirmedSlope { get; init; }
}
public sealed record ShaftOpeningElement(string Id, string LevelId, IReadOnlyList<Point2> Boundary, double HeightMm)
{
    public string? TopLevelId { get; init; }
    public double BaseOffsetMm { get; init; }
    public double TopOffsetMm { get; init; }
}

public sealed record SemanticBuildingModel
{
    public ProjectInfo ProjectInfo { get; init; } = new();
    public IReadOnlyList<BuildingLevel> Levels { get; init; } = [];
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
    public IReadOnlyList<TextNoteElement> TextNotes { get; init; } = [];
}
