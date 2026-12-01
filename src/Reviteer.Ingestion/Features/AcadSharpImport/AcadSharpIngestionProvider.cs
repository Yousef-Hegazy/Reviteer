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

    public Task<RawCadGraph> ImportRawAsync(string path, bool normalizeArabic = true, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return Task.Run(() => ImportRaw(path, normalizeArabic, cancellationToken), cancellationToken);
    }

    private static RawCadGraph Import(string path, double? overrideScale, bool normalizeArabic, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var reader = CadReaderFactory.CreateReader(path);
        var document = reader.Read();
        token.ThrowIfCancellationRequested();
        var scale = UnitScale((int)document.Header.InsUnits, overrideScale);
        var graph = BuildGraph(document, path, scale, unitsLabel: "mm", token);
        token.ThrowIfCancellationRequested();
        return CadNormalizer.Normalize(graph, 4, normalizeArabic: normalizeArabic).Graph;
    }

    private static RawCadGraph ImportRaw(string path, bool normalizeArabic, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var reader = CadReaderFactory.CreateReader(path);
        var document = reader.Read();
        token.ThrowIfCancellationRequested();
        var graph = BuildGraph(document, path, scale: 1.0, unitsLabel: "raw", token);
        token.ThrowIfCancellationRequested();
        return CadNormalizer.NormalizeTextOnly(graph, normalizeArabic: normalizeArabic);
    }

    private static RawCadGraph BuildGraph(CadDocument document, string path, double scale, string unitsLabel, CancellationToken token)
    {
        var layers = document.Layers.Select(layer => new CadLayer(layer.Name, layer.Color.Index, layer.IsOn))
            .OrderBy(layer => layer.Name, StringComparer.Ordinal).ToArray();
        var entities = ConvertEntities(document.Entities, scale, token);
        var blocks = document.BlockRecords.Where(b => !b.Name.StartsWith('*'))
            .Select(b => new CadBlock(b.Name, ConvertEntities(b.Entities, scale, token), b.AttributeDefinitions.Select(a => new CadBlockTag(a.Tag, a.Value)).ToArray())
            {
                XrefPath = string.IsNullOrEmpty(b.BlockEntity.XRefPath) ? null : b.BlockEntity.XRefPath,
                BasePoint = Point(b.BlockEntity.BasePoint.X, b.BlockEntity.BasePoint.Y, b.BlockEntity.BasePoint.Z, scale),
            }).OrderBy(b => b.Name, StringComparer.Ordinal).ToArray();
        var insBase = document.Header.ModelSpaceInsertionBase;
        return new RawCadGraph
        {
            SourceFileName = Path.GetFileName(path),
            SourceFilePath = Path.GetFullPath(path),
            SourceInsUnits = (int)document.Header.InsUnits,
            Units = unitsLabel,
            Origin = Point(insBase.X, insBase.Y, insBase.Z, scale),
            Layers = layers,
            Entities = entities,
            Blocks = blocks
        };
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
                Insert insert => new CadEntity(id, layer, "INSERT", [Point(insert.InsertPoint.X, insert.InsertPoint.Y, insert.InsertPoint.Z, scale)], BlockName: insert.Block.Name)
                {
                    RotationDeg = Degrees(insert.Rotation),
                    Scale = Point(insert.XScale, insert.YScale, insert.ZScale, 1),
                    Normal = Point(insert.Normal.X, insert.Normal.Y, insert.Normal.Z, 1),
                    Attributes = insert.Attributes.Select((a, idx) => ConvertBlockTag(a, id, layer, idx, scale)).ToArray(),
                    XrefPath = string.IsNullOrEmpty(insert.Block.BlockEntity.XRefPath) ? null : insert.Block.BlockEntity.XRefPath
                },
                MText text => CreateMTextEntity(id, layer, text, scale),
                AttributeEntity attribute => CreateTextEntity(id, layer, "ATTRIB", attribute, scale),
                TextEntity text => CreateTextEntity(id, layer, "TEXT", text, scale),
                _ => null,
            };
            if (converted is not null) result.Add(converted);
        }
        return result.OrderBy(e => e.Id, StringComparer.Ordinal).ToArray();
    }

    private static CadEntity CreateTextEntity(string id, string layer, string type, TextEntity text, double scale)
    {
        var placement = ResolveTextPlacement(text);
        var points = text.HorizontalAlignment is TextHorizontalAlignment.Aligned or TextHorizontalAlignment.Fit
            ? new[] { Point(text.InsertPoint.X, text.InsertPoint.Y, text.InsertPoint.Z, scale), Point(text.AlignmentPoint.X, text.AlignmentPoint.Y, text.AlignmentPoint.Z, scale) }
            : new[] { Point(placement.X, placement.Y, placement.Z, scale) };
        return new CadEntity(id, layer, type, points, text.Value)
        {
            OriginalText = text.Value,
            RotationDeg = FiniteDeg(text.Rotation),
            TextHeightMm = FinitePositive(text.Height, scale),
            HorizontalAlignment = text.HorizontalAlignment.ToString(),
            VerticalAlignment = text.VerticalAlignment.ToString(),
            Normal = Point(text.Normal.X, text.Normal.Y, text.Normal.Z, 1),
            TextStyleName = NullIfEmpty(text.Style?.Name),
            FontName = NullIfEmpty(text.Style?.Filename),
            BigFontName = NullIfEmpty(text.Style?.BigFontFilename)
        };
    }

    private static CadEntity CreateMTextEntity(string id, string layer, MText text, double scale)
    {
        var (hAlign, vAlign) = MapAttachment(text.AttachmentPoint);
        return new CadEntity(id, layer, "MTEXT", [Point(text.InsertPoint.X, text.InsertPoint.Y, text.InsertPoint.Z, scale)], text.Value)
        {
            OriginalText = text.Value,
            RotationDeg = FiniteDeg(text.Rotation),
            TextHeightMm = FinitePositive(text.Height, scale),
            HorizontalAlignment = hAlign,
            VerticalAlignment = vAlign,
            Normal = Point(text.Normal.X, text.Normal.Y, text.Normal.Z, 1),
            TextStyleName = NullIfEmpty(text.Style?.Name),
            FontName = NullIfEmpty(text.Style?.Filename),
            BigFontName = NullIfEmpty(text.Style?.BigFontFilename)
        };
    }

    private static CadBlockTag ConvertBlockTag(AttributeEntity attr, string insertId, string insertLayer, int index, double scale)
    {
        var placement = ResolveTextPlacement(attr);
        var attrId = attr.Handle != 0 ? attr.Handle.ToString("X", CultureInfo.InvariantCulture) : $"{insertId}:attr:{index}";
        return new CadBlockTag(attr.Tag, attr.Value)
        {
            Id = attrId,
            Layer = NullIfEmpty(attr.Layer?.Name) ?? insertLayer,
            Position = Point(placement.X, placement.Y, placement.Z, scale),
            RotationDeg = FiniteDeg(attr.Rotation),
            TextHeightMm = FinitePositive(attr.Height, scale),
            HorizontalAlignment = attr.HorizontalAlignment.ToString(),
            VerticalAlignment = attr.VerticalAlignment.ToString(),
            OriginalValue = attr.Value,
            TextStyleName = NullIfEmpty(attr.Style?.Name),
            FontName = NullIfEmpty(attr.Style?.Filename),
            BigFontName = NullIfEmpty(attr.Style?.BigFontFilename)
        };
    }

    private static CSMath.XYZ ResolveTextPlacement(TextEntity text)
    {
        var isJustified = text.HorizontalAlignment != TextHorizontalAlignment.Left ||
                          text.VerticalAlignment != TextVerticalAlignmentType.Baseline;
        var hasAlignPoint = text.AlignmentPoint.X != 0 || text.AlignmentPoint.Y != 0 || text.AlignmentPoint.Z != 0;
        if (isJustified &&
            text.HorizontalAlignment is not (TextHorizontalAlignment.Aligned or TextHorizontalAlignment.Fit) &&
            hasAlignPoint)
        {
            return text.AlignmentPoint;
        }
        return text.InsertPoint;
    }

    private static (string Horizontal, string Vertical) MapAttachment(AttachmentPointType attachment) => attachment switch
    {
        AttachmentPointType.TopLeft => ("Left", "Top"),
        AttachmentPointType.TopCenter => ("Center", "Top"),
        AttachmentPointType.TopRight => ("Right", "Top"),
        AttachmentPointType.MiddleLeft => ("Left", "Middle"),
        AttachmentPointType.MiddleCenter => ("Center", "Middle"),
        AttachmentPointType.MiddleRight => ("Right", "Middle"),
        AttachmentPointType.BottomLeft => ("Left", "Bottom"),
        AttachmentPointType.BottomCenter => ("Center", "Bottom"),
        AttachmentPointType.BottomRight => ("Right", "Bottom"),
        _ => ("Left", "Top")
    };

    private static double? FiniteDeg(double radians)
    {
        var deg = Degrees(radians);
        return double.IsFinite(deg) ? deg : null;
    }

    private static double? FinitePositive(double value, double scale)
    {
        var scaled = value * scale;
        return double.IsFinite(scaled) && scaled > 0 ? scaled : null;
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private static Point3 Point(double x, double y, double z, double scale) => new(x * scale, y * scale, z * scale);
    private static double Degrees(double radians) => radians * 180 / Math.PI;

    private static double UnitScale(int units, double? unitlessScale)
    {
        var (_, headerScale) = CadUnitAnalyzer.GetInsUnitsInfo(units);
        var scale = units == 0
            ? unitlessScale ?? throw new InvalidDataException("Unitless drawing requires an explicit millimeters-per-unit scale.")
            : headerScale ?? throw new InvalidDataException($"Unsupported drawing units: {units}.");
        return double.IsFinite(scale) && scale > 0 ? scale : throw new ArgumentOutOfRangeException(nameof(unitlessScale));
    }
}
