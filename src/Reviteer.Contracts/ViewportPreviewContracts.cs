namespace Reviteer.Contracts;

public sealed record ViewportCadEntity(
    string Id,
    string Layer,
    string Type,
    IReadOnlyList<Point3> Points,
    string? BlockName = null)
{
    public bool? IsClosed { get; init; }
    public IReadOnlyList<double>? VertexBulges { get; init; }
    public double? RadiusMm { get; init; }
    public double? StartAngleDeg { get; init; }
    public double? EndAngleDeg { get; init; }
    public double? RotationDeg { get; init; }
    public Point3? Scale { get; init; }
    public string? XrefPath { get; init; }
    public string? Text { get; init; }
    public double? TextHeightMm { get; init; }
    public string? HorizontalAlignment { get; init; }
    public string? VerticalAlignment { get; init; }
}

public sealed record ViewportTextLabel(
    string Id,
    string SourceEntityId,
    string Layer,
    string SourceKind,
    string Text,
    Point3 Position,
    double RotationDeg,
    double HeightMm,
    string HorizontalAlignment,
    string VerticalAlignment,
    CadTextDisposition Disposition)
{
    public string? OriginalText { get; init; }
    public string? BlockName { get; init; }
    public string? TagName { get; init; }
    public string? FontName { get; init; }
    public string? DiagnosticCode { get; init; }
    public string? DiagnosticDetail { get; init; }
    public string? MatchedRoomId { get; init; }
    public string? XrefPath { get; init; }
}

public sealed record ViewportCadBlock(
    string Name,
    IReadOnlyList<ViewportCadEntity> Entities)
{
    public Point3? BasePoint { get; init; }
}

public sealed record ViewportCadGraph
{
    public IReadOnlyList<CadLayer> Layers { get; init; } = [];
    public IReadOnlyList<ViewportCadEntity> Entities { get; init; } = [];
    public IReadOnlyList<ViewportCadBlock> Blocks { get; init; } = [];
    public IReadOnlyList<ViewportTextLabel> TextLabels { get; init; } = [];
}

public sealed record ViewportWallElement(
    string Id,
    string LevelId,
    Point2 Start,
    Point2 End,
    double ThicknessMm,
    double HeightMm)
{
    public string? SourceLayer { get; init; }
}

public sealed record ViewportOpeningElement(
    string Id,
    string WallId,
    Point2 Position,
    double WidthMm,
    double HeightMm,
    double SillHeightMm = 0);

public sealed record ViewportFloorSlab(string Id, IReadOnlyList<Point2> Boundary)
{
    public string? LevelId { get; init; }
    public double ThicknessMm { get; init; } = 200;
    public double HeightOffsetMm { get; init; }
    public IReadOnlyList<IReadOnlyList<Point2>> InnerBoundaries { get; init; } = [];
}

public sealed record ViewportRoofElement(
    string Id,
    string LevelId,
    IReadOnlyList<Point2> Boundary,
    double ThicknessMm,
    double SlopePercent,
    double HeightOffsetMm = 0)
{
    public IReadOnlyList<IReadOnlyList<Point2>> InnerBoundaries { get; init; } = [];
    public bool HasConfirmedSlope { get; init; }
}

public sealed record ViewportShaftOpeningElement(
    string Id,
    string LevelId,
    IReadOnlyList<Point2> Boundary,
    double HeightMm)
{
    public string? TopLevelId { get; init; }
}

public sealed record ViewportRoomElement(string Id, IReadOnlyList<Point2> Boundary)
{
    public string? Name { get; init; }
    public string? Number { get; init; }
}

public sealed record ViewportColumnElement(
    string Id,
    string LevelId,
    Point2 Position,
    double WidthMm,
    double DepthMm,
    double HeightMm,
    double RotationDeg = 0)
{
    public string? SourceLayer { get; init; }
}

public sealed record ViewportSemanticModel
{
    public IReadOnlyList<BuildingLevel> Levels { get; init; } = [];
    public IReadOnlyList<ViewportWallElement> Walls { get; init; } = [];
    public IReadOnlyList<ViewportOpeningElement> Openings { get; init; } = [];
    public IReadOnlyList<ViewportFloorSlab> FloorSlabs { get; init; } = [];
    public IReadOnlyList<ViewportRoomElement> Rooms { get; init; } = [];
    public IReadOnlyList<ViewportColumnElement> Columns { get; init; } = [];
    public IReadOnlyList<ViewportRoofElement> Roofs { get; init; } = [];
    public IReadOnlyList<ViewportShaftOpeningElement> ShaftOpenings { get; init; } = [];
}

public sealed record ViewportPreviewResponse(
    long Revision,
    ViewportCadGraph RawCadGraph,
    ViewportSemanticModel SemanticModel);

public sealed record GetConversionPreviewRequest(
    long? ExpectedRevision = null,
    int? MaxChunkBytes = null,
    bool? AllowChunked = null);

public sealed record GetConversionPreviewChunkRequest(long Revision, int ChunkIndex);

public sealed record CancelConversionPreviewRequest(long? Revision = null);

public sealed record ViewportPreviewChunkResponse(
    long Revision,
    int ChunkIndex,
    int TotalChunks,
    int TotalChars,
    string ChunkData,
    IReadOnlyList<string>? Layers = null,
    string? LevelName = null);
