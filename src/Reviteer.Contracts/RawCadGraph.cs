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
}
public sealed record CadBlockTag(string Tag, string Value);
public sealed record CadBlock(string Name, IReadOnlyList<CadEntity> Entities, IReadOnlyList<CadBlockTag> Attributes)
{
    public string? XrefPath { get; init; }
    public Point3? BasePoint { get; init; }
}
public sealed record RawCadGraph
{
    public string SourceFileName { get; init; } = string.Empty;
    public string Units { get; init; } = "mm";
    public Point3 Origin { get; init; } = new(0, 0, 0);
    public IReadOnlyList<CadLayer> Layers { get; init; } = [];
    public IReadOnlyList<CadEntity> Entities { get; init; } = [];
    public IReadOnlyList<CadBlock> Blocks { get; init; } = [];
}
