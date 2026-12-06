namespace Reviteer.Contracts;

public sealed record Point2(double X, double Y);
public sealed record Point3(double X, double Y, double Z);
public sealed record CadLayer(string Name, int ColorIndex, bool IsVisible = true);
public sealed record CadEntity(string Id, string Layer, string Type, IReadOnlyList<Point3> Points, string? Text = null, string? BlockName = null)
{
    public bool? IsClosed { get; init; }
    public IReadOnlyList<double>? VertexBulges { get; init; }
    public double? RadiusMm { get; init; }
    public double? StartAngleDeg { get; init; }
    public double? EndAngleDeg { get; init; }
    public Point3? Normal { get; init; }
    public double? RotationDeg { get; init; }
    public Point3? Scale { get; init; }
    public IReadOnlyList<CadBlockTag>? Attributes { get; init; }
    public string? XrefPath { get; init; }
    public string? OriginalText { get; init; }
    public double? TextHeightMm { get; init; }
    public string? HorizontalAlignment { get; init; }
    public string? VerticalAlignment { get; init; }
    public string? TextStyleName { get; init; }
    public string? FontName { get; init; }
    public string? BigFontName { get; init; }
    public string? TextDiagnosticCode { get; init; }
    public string? TextDiagnosticDetail { get; init; }
    public string? SourceFileId { get; init; }
    public string? OriginalSourceId { get; init; }
}
public sealed record CadBlockTag(string Tag, string Value)
{
    public string? Id { get; init; }
    public string? Layer { get; init; }
    public Point3? Position { get; init; }
    public double? RotationDeg { get; init; }
    public double? TextHeightMm { get; init; }
    public string? HorizontalAlignment { get; init; }
    public string? VerticalAlignment { get; init; }
    public string? OriginalValue { get; init; }
    public string? TextStyleName { get; init; }
    public string? FontName { get; init; }
    public string? BigFontName { get; init; }
    public string? TextDiagnosticCode { get; init; }
    public string? TextDiagnosticDetail { get; init; }
    public string? SourceFileId { get; init; }
    public string? OriginalSourceId { get; init; }
}
public sealed record CadIngestDiagnostic(string Code, string Layer, string EntityType, int Count);
public sealed record CadBlock(string Name, IReadOnlyList<CadEntity> Entities, IReadOnlyList<CadBlockTag> Attributes)
{
    public string? XrefPath { get; init; }
    public Point3? BasePoint { get; init; }
    public string? SourceFileId { get; init; }
    public string? OriginalBlockName { get; init; }
}
public sealed record RawCadGraph
{
    public string SourceFileName { get; init; } = string.Empty;
    public string? SourceFilePath { get; init; }
    public int? SourceInsUnits { get; init; }
    public string? FileNamespace { get; init; }
    public CadTransformSpec? Transform { get; init; }
    public string Units { get; init; } = "mm";
    public Point3 Origin { get; init; } = new(0, 0, 0);
    public IReadOnlyList<CadLayer> Layers { get; init; } = [];
    public IReadOnlyList<CadEntity> Entities { get; init; } = [];
    public IReadOnlyList<CadBlock> Blocks { get; init; } = [];
    public IReadOnlyList<CadIngestDiagnostic> Diagnostics { get; init; } = [];
}
