using System.Globalization;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using Reviteer.Contracts;
using Reviteer.Ingestion.Features.Normalization;
using CadLine = ACadSharp.Entities.Line;

namespace Reviteer.Ingestion.Features.AcadSharpImport;

public sealed class AcadSharpIngestionProvider : ICadIngestionProvider
{
    public Task<RawCadGraph> ImportAsync(string path, double? unitlessMillimetersPerUnit = null, CancellationToken cancellationToken = default) =>
        ImportAsync(path, unitlessMillimetersPerUnit, normalizeArabic: true, cancellationToken);

    public Task<RawCadGraph> ImportAsync(string path, double? unitlessMillimetersPerUnit, bool normalizeArabic, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return Task.Run(() => Import(path, unitlessMillimetersPerUnit, normalizeArabic, cancellationToken), cancellationToken);
    }

    private static RawCadGraph Import(string path, double? overrideScale, bool normalizeArabic, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var reader = CadReaderFactory.CreateReader(path);
        var document = reader.Read();
        token.ThrowIfCancellationRequested();
        var scale = UnitScale((int)document.Header.InsUnits, overrideScale);
        var layers = document.Layers.Select(layer => new CadLayer(layer.Name, layer.Color.Index, layer.IsOn))
            .OrderBy(layer => layer.Name, StringComparer.Ordinal).ToArray();
        var entities = ConvertEntities(document.Entities, scale, token);
        var blocks = document.BlockRecords.Where(b => !b.Name.StartsWith('*'))
            .Select(b => new CadBlock(b.Name, ConvertEntities(b.Entities, scale, token), b.AttributeDefinitions.Select(a => new CadBlockTag(a.Tag, a.Value)).ToArray())
            {
                XrefPath = string.IsNullOrEmpty(b.BlockEntity.XRefPath) ? null : b.BlockEntity.XRefPath,
                BasePoint = Point(b.BlockEntity.BasePoint.X, b.BlockEntity.BasePoint.Y, b.BlockEntity.BasePoint.Z, scale),
            }).OrderBy(b => b.Name, StringComparer.Ordinal).ToArray();
        var graph = new RawCadGraph { SourceFileName = Path.GetFileName(path), Layers = layers, Entities = entities, Blocks = blocks };
        token.ThrowIfCancellationRequested();
        return CadNormalizer.Normalize(graph, 4, normalizeArabic: normalizeArabic).Graph;
    }

    private static CadEntity[] ConvertEntities(IEnumerable<Entity> entities, double scale, CancellationToken token)
    {
        var result = new List<CadEntity>();
        foreach (var entity in entities)
        {
            token.ThrowIfCancellationRequested();
            var id = entity.Handle.ToString("X", CultureInfo.InvariantCulture);
            var layer = entity.Layer.Name;
            CadEntity? converted = entity switch
            {
                CadLine line => new(id, layer, "LINE", [Point(line.StartPoint.X, line.StartPoint.Y, line.StartPoint.Z, scale), Point(line.EndPoint.X, line.EndPoint.Y, line.EndPoint.Z, scale)]),
                Arc arc => new CadEntity(id, layer, "ARC", [Point(arc.Center.X, arc.Center.Y, arc.Center.Z, scale)]) { RadiusMm = arc.Radius * scale, StartAngleDeg = Degrees(arc.StartAngle), EndAngleDeg = Degrees(arc.EndAngle), Normal = Point(arc.Normal.X, arc.Normal.Y, arc.Normal.Z, 1) },
                Circle circle => new CadEntity(id, layer, "CIRCLE", [Point(circle.Center.X, circle.Center.Y, circle.Center.Z, scale)]) { RadiusMm = circle.Radius * scale, Normal = Point(circle.Normal.X, circle.Normal.Y, circle.Normal.Z, 1) },
                LwPolyline poly => new CadEntity(id, layer, "LWPOLYLINE", poly.Vertices.Select(v => Point(v.Location.X, v.Location.Y, poly.Elevation, scale)).ToArray()) { IsClosed = poly.IsClosed, VertexBulges = poly.Vertices.Select(v => v.Bulge).ToArray(), Normal = Point(poly.Normal.X, poly.Normal.Y, poly.Normal.Z, 1) },
                Polyline2D poly => new CadEntity(id, layer, "POLYLINE2D", poly.Vertices.Select(v => Point(v.Location.X, v.Location.Y, v.Location.Z + poly.Elevation, scale)).ToArray()) { IsClosed = poly.IsClosed, VertexBulges = poly.Vertices.Select(v => v.Bulge).ToArray(), Normal = Point(poly.Normal.X, poly.Normal.Y, poly.Normal.Z, 1) },
                Polyline3D poly => new CadEntity(id, layer, "POLYLINE3D", poly.Vertices.Select(v => Point(v.Location.X, v.Location.Y, v.Location.Z, scale)).ToArray()) { IsClosed = poly.IsClosed, VertexBulges = poly.Vertices.Select(v => v.Bulge).ToArray(), Normal = Point(poly.Normal.X, poly.Normal.Y, poly.Normal.Z, 1) },
                Insert insert => new CadEntity(id, layer, "INSERT", [Point(insert.InsertPoint.X, insert.InsertPoint.Y, insert.InsertPoint.Z, scale)], BlockName: insert.Block.Name) { RotationDeg = Degrees(insert.Rotation), Scale = Point(insert.XScale, insert.YScale, insert.ZScale, 1), Normal = Point(insert.Normal.X, insert.Normal.Y, insert.Normal.Z, 1), Attributes = insert.Attributes.Select(a => new CadBlockTag(a.Tag, a.Value)).ToArray(), XrefPath = string.IsNullOrEmpty(insert.Block.BlockEntity.XRefPath) ? null : insert.Block.BlockEntity.XRefPath },
                MText text => new(id, layer, "MTEXT", [Point(text.InsertPoint.X, text.InsertPoint.Y, text.InsertPoint.Z, scale)], text.Value),
                AttributeEntity attribute => new(id, layer, "ATTRIB", [Point(attribute.InsertPoint.X, attribute.InsertPoint.Y, attribute.InsertPoint.Z, scale)], attribute.Value),
                TextEntity text => new(id, layer, "TEXT", [Point(text.InsertPoint.X, text.InsertPoint.Y, text.InsertPoint.Z, scale)], text.Value),
                _ => null,
            };
            if (converted is not null) result.Add(converted);
        }
        return result.OrderBy(e => e.Id, StringComparer.Ordinal).ToArray();
    }

    private static Point3 Point(double x, double y, double z, double scale) => new(x * scale, y * scale, z * scale);
    private static double Degrees(double radians) => radians * 180 / Math.PI;

    private static double UnitScale(int units, double? unitlessScale)
    {
        var scale = units switch
        {
            0 => unitlessScale ?? throw new InvalidDataException("Unitless drawing requires an explicit millimeters-per-unit scale."),
            1 => 25.4,
            2 => 304.8,
            3 => 1609344,
            4 => 1,
            5 => 10,
            6 => 1000,
            7 => 1000000,
            8 => 0.0000254,
            9 => 0.0254,
            10 => 914.4,
            11 => 1e-7,
            12 => 1e-6,
            13 => 0.001,
            14 => 100,
            15 => 10000,
            16 => 100000,
            17 => 1e12,
            18 => 1.495978707e14,
            19 => 9.4607304725808e18,
            20 => 3.0856775814913673e19,
            21 => 304.8006096012192,
            22 => 25.4000508001016,
            23 => 914.4018288036576,
            24 => 1609347.2186944373,
            _ => throw new InvalidDataException($"Unsupported drawing units: {units}."),
        };
        return double.IsFinite(scale) && scale > 0 ? scale : throw new ArgumentOutOfRangeException(nameof(unitlessScale));
    }
}
