using Reviteer.Contracts;

namespace Reviteer.Ingestion.Features.Normalization;

/// <summary>Mapping: source coordinates multiplied by scale, minus origin, yields local millimeters.</summary>
public sealed record CadTransform(double MillimetersPerUnit, Point3 OriginMm, bool Rebased, string UnitEvidence);
public sealed record NormalizedCad(RawCadGraph Graph, CadTransform Transform);

public static class CadNormalizer
{
    private const double RebaseThresholdMm = 1_000_000;
    private static readonly double[] MetricScales = [1, 10, 1000];

    public static RawCadGraph NormalizeTextOnly(RawCadGraph source, bool visualArabic = false, bool normalizeArabic = true)
    {
        ArgumentNullException.ThrowIfNull(source);
        var zero = new Point3(0, 0, 0);
        return source with
        {
            Entities = source.Entities.Select(e => ConvertEntity(e, 1.0, zero, visualArabic, normalizeArabic)).ToArray(),
            Blocks = source.Blocks.Select(b => b with
            {
                Entities = b.Entities.Select(e => ConvertEntity(e, 1.0, zero, visualArabic, normalizeArabic)).ToArray(),
                Attributes = b.Attributes.Select(a => NormalizeTag(a, 1.0, zero, visualArabic, normalizeArabic)).ToArray(),
            }).ToArray(),
        };
    }

    public static RawCadGraph ApplyTransform(RawCadGraph source, CadTransformSpec transform, bool visualArabic = false, bool normalizeArabic = true)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(transform);
        var zero = new Point3(0, 0, 0);
        var scale = transform.MillimetersPerUnit;
        var scaledEntities = source.Entities.Select(e => ConvertEntity(e, scale, zero, visualArabic, normalizeArabic))
            .Select(e => CadCoordinateTransform.TransformEntityFromMm(e, transform))
            .ToArray();
        var blocks = source.Blocks.Select(b => b with
        {
            BasePoint = b.BasePoint is null ? null : ConvertPoint(b.BasePoint, scale, zero),
            Entities = b.Entities.Select(e => ConvertEntity(e, scale, zero, visualArabic, normalizeArabic)).ToArray(),
            Attributes = b.Attributes.Select(a => NormalizeTag(a, scale, zero, visualArabic, normalizeArabic)).ToArray(),
        }).ToArray();

        return source with
        {
            Units = "mm",
            Origin = transform.SourceOriginMm,
            Transform = transform,
            Entities = scaledEntities,
            Blocks = blocks,
        };
    }

    /// <param name="insUnits">DXF $INSUNITS code; use 4 for graphs already converted to millimeters.</param>
    /// <param name="referenceWidths">Known door or wall widths in drawing units, if available.</param>
    public static NormalizedCad Normalize(RawCadGraph source, int insUnits, IReadOnlyList<double>? referenceWidths = null,
        double? unitlessMillimetersPerUnit = null, bool visualArabic = false, bool normalizeArabic = true)
    {
        ArgumentNullException.ThrowIfNull(source);
        var (scale, evidence) = ResolveUnits(insUnits, referenceWidths, unitlessMillimetersPerUnit);
        var blocksByName = source.Blocks.ToDictionary(b => b.Name, StringComparer.OrdinalIgnoreCase);
        var rawPoints = source.Entities.SelectMany(e => e.Points).ToArray();
        if (rawPoints.Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y) || !double.IsFinite(p.Z)) ||
            source.Blocks.SelectMany(b => b.Entities).SelectMany(e => e.Points).Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y) || !double.IsFinite(p.Z)))
            throw new InvalidDataException("Coordinates must be finite.");
        var resolvedPoints = ResolveWorldPoints(source.Entities, blocksByName);
        IReadOnlyList<Point3> boundsPoints = resolvedPoints.Count > 0 ? resolvedPoints : rawPoints;
        var far = boundsPoints.Any(p => Math.Abs(p.X * scale) > RebaseThresholdMm || Math.Abs(p.Y * scale) > RebaseThresholdMm);
        var origin = far ? new Point3(boundsPoints.Min(p => p.X) * scale, boundsPoints.Min(p => p.Y) * scale, 0) : new Point3(0, 0, 0);
        var zero = new Point3(0, 0, 0);
        var entities = source.Entities.Select(e => ConvertEntity(e, scale, origin, visualArabic, normalizeArabic)).ToArray();
        var blocks = source.Blocks.Select(b => b with
        {
            BasePoint = b.BasePoint is null ? null : ConvertPoint(b.BasePoint, scale, zero),
            Entities = b.Entities.Select(e => ConvertEntity(e, scale, zero, visualArabic, normalizeArabic)).ToArray(),
            Attributes = b.Attributes.Select(a => NormalizeTag(a, scale, zero, visualArabic, normalizeArabic)).ToArray(),
        }).ToArray();
        var graph = source with
        {
            Units = "mm",
            Origin = origin,
            Entities = entities,
            Blocks = blocks,
        };
        return new NormalizedCad(graph, new CadTransform(scale, origin, far, evidence));
    }

    private static (double Scale, string Evidence) ResolveUnits(int units, IReadOnlyList<double>? widths, double? unitless)
    {
        double? scale = units switch { 4 => 1, 5 => 10, 6 => 1000, 0 => unitless, _ => null };
        if (units != 0 && scale is null) throw new InvalidDataException($"Unsupported $INSUNITS code: {units}.");
        if (scale is not null && (!double.IsFinite(scale.Value) || scale <= 0))
            throw new ArgumentOutOfRangeException(nameof(unitless));
        var samples = widths?.Where(w => double.IsFinite(w) && w > 0).ToArray() ?? [];
        if (scale is null)
        {
            var candidates = MetricScales
                .Where(s => samples.Length > 0 && samples.All(w => w * s >= 70 && w * s <= 1400)).ToArray();
            if (candidates.Length != 1)
                throw new InvalidDataException("Unitless drawing requires an explicit scale or unambiguous door/wall width evidence.");
            return (candidates[0], "width heuristic");
        }
        var evidence = samples.Length == 0 ? (units == 0 ? "explicit scale" : "$INSUNITS") :
            samples.All(w => w * scale >= 70 && w * scale <= 1400) ? "$INSUNITS verified by widths" : "$INSUNITS conflicts with widths";
        return (scale.Value, evidence);
    }

    private static CadEntity ConvertEntity(CadEntity entity, double scale, Point3 origin, bool visualArabic, bool normalizeArabic)
    {
        var isTextBearing = entity.Type is "TEXT" or "MTEXT" or "ATTRIB" || entity.Text is not null;
        string? normalizedText = entity.Text;
        string? originalText = entity.OriginalText;
        string? diagnosticCode = entity.TextDiagnosticCode;
        string? diagnosticDetail = entity.TextDiagnosticDetail;

        if (isTextBearing && (entity.OriginalText is not null || entity.Text is not null))
        {
            var raw = entity.OriginalText ?? entity.Text ?? string.Empty;
            var processed = CadTextProcessor.Process(raw, entity.Type, entity.FontName, entity.BigFontName, visualArabic, normalizeArabic);
            originalText = processed.OriginalText;
            normalizedText = processed.NormalizedText;
            diagnosticCode = processed.DiagnosticCode;
            diagnosticDetail = processed.DiagnosticDetail;
        }

        return entity with
        {
            Points = entity.Points.Select(p => ConvertPoint(p, scale, origin)).ToArray(),
            RadiusMm = entity.RadiusMm * scale,
            TextHeightMm = entity.TextHeightMm * scale,
            Text = normalizedText,
            OriginalText = originalText,
            TextDiagnosticCode = diagnosticCode,
            TextDiagnosticDetail = diagnosticDetail,
            Attributes = entity.Attributes?.Select(a => NormalizeTag(a, scale, origin, visualArabic, normalizeArabic)).ToArray(),
        };
    }

    private static CadBlockTag NormalizeTag(CadBlockTag tag, double scale, Point3 origin, bool visualArabic, bool normalizeArabic)
    {
        var raw = tag.OriginalValue ?? tag.Value;
        var processed = CadTextProcessor.Process(raw, "ATTRIB", tag.FontName, tag.BigFontName, visualArabic, normalizeArabic);
        return tag with
        {
            Value = processed.NormalizedText,
            OriginalValue = processed.OriginalText,
            Position = tag.Position is null ? null : ConvertPoint(tag.Position, scale, origin),
            TextHeightMm = tag.TextHeightMm * scale,
            TextDiagnosticCode = processed.DiagnosticCode,
            TextDiagnosticDetail = processed.DiagnosticDetail,
        };
    }

    private static Point3 ConvertPoint(Point3 point, double scale, Point3 origin) =>
        new(point.X * scale - origin.X, point.Y * scale - origin.Y, point.Z * scale - origin.Z);

    private static List<Point3> ResolveWorldPoints(IReadOnlyList<CadEntity> entities, Dictionary<string, CadBlock> blocks)
    {
        var result = new List<Point3>();
        var active = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entity in entities)
            CollectWorldPoints(entity, blocks, active, 1, 0, 0, 1, 0, 0, result);
        return result;
    }

    private static void CollectWorldPoints(CadEntity entity, Dictionary<string, CadBlock> blocks, HashSet<string> active,
        double a, double b, double c, double d, double tx, double ty, List<Point3> output)
    {
        if (entity.Type.Equals("INSERT", StringComparison.OrdinalIgnoreCase))
        {
            if (entity.BlockName is null || entity.Points.Count == 0 || !blocks.TryGetValue(entity.BlockName, out var block))
                return;
            if (!active.Add(block.Name))
                return;
            var p = entity.Points[0];
            var sx = entity.Scale?.X is > 0 or < 0 ? entity.Scale.X : 1;
            var sy = entity.Scale?.Y is > 0 or < 0 ? entity.Scale.Y : 1;
            var rad = (entity.RotationDeg ?? 0) * Math.PI / 180;
            var ia = Math.Cos(rad) * sx;
            var ib = -Math.Sin(rad) * sy;
            var ic = Math.Sin(rad) * sx;
            var id = Math.Cos(rad) * sy;
            var ox = block.BasePoint?.X ?? 0;
            var oy = block.BasePoint?.Y ?? 0;
            var itx = p.X - ia * ox - ib * oy;
            var ity = p.Y - ic * ox - id * oy;
            var na = a * ia + b * ic;
            var nb = a * ib + b * id;
            var nc = c * ia + d * ic;
            var nd = c * ib + d * id;
            var ntx = a * itx + b * ity + tx;
            var nty = c * itx + d * ity + ty;
            foreach (var child in block.Entities)
                CollectWorldPoints(child, blocks, active, na, nb, nc, nd, ntx, nty, output);
            active.Remove(block.Name);
            return;
        }
        foreach (var pt in entity.Points)
            output.Add(new(a * pt.X + b * pt.Y + tx, c * pt.X + d * pt.Y + ty, pt.Z));
    }
}
