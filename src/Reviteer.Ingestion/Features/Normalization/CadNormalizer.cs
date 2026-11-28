using Reviteer.Contracts;

namespace Reviteer.Ingestion.Features.Normalization;

/// <summary>Mapping: source coordinates multiplied by scale, minus origin, yields local millimeters.</summary>
public sealed record CadTransform(double MillimetersPerUnit, Point3 OriginMm, bool Rebased, string UnitEvidence);
public sealed record NormalizedCad(RawCadGraph Graph, CadTransform Transform);

public static class CadNormalizer
{
    private const double RebaseThresholdMm = 1_000_000;
    private static readonly double[] MetricScales = [1, 10, 1000];

    /// <param name="insUnits">DXF $INSUNITS code; use 4 for graphs already converted to millimeters.</param>
    /// <param name="referenceWidths">Known door or wall widths in drawing units, if available.</param>
    public static NormalizedCad Normalize(RawCadGraph source, int insUnits, IReadOnlyList<double>? referenceWidths = null,
        double? unitlessMillimetersPerUnit = null, bool visualArabic = false)
    {
        ArgumentNullException.ThrowIfNull(source);
        var (scale, evidence) = ResolveUnits(insUnits, referenceWidths, unitlessMillimetersPerUnit);
        var points = source.Entities.SelectMany(e => e.Points).ToArray();
        if (points.Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y) || !double.IsFinite(p.Z)))
            throw new InvalidDataException("Coordinates must be finite.");
        var far = points.Any(p => Math.Abs(p.X * scale) > RebaseThresholdMm || Math.Abs(p.Y * scale) > RebaseThresholdMm);
        var origin = far ? new Point3(points.Min(p => p.X) * scale, points.Min(p => p.Y) * scale, 0) : new Point3(0, 0, 0);
        var zero = new Point3(0, 0, 0);
        var graph = source with
        {
            Units = "mm",
            Origin = origin,
            Entities = source.Entities.Select(e => ConvertEntity(e, scale, origin, visualArabic)).ToArray(),
            Blocks = source.Blocks.Select(b => b with
            {
                BasePoint = b.BasePoint is null ? null : ConvertPoint(b.BasePoint, scale, zero),
                Entities = b.Entities.Select(e => ConvertEntity(e, scale, zero, visualArabic)).ToArray(),
                Attributes = b.Attributes.Select(a => NormalizeTag(a, visualArabic)).ToArray(),
            }).ToArray(),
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

    private static CadEntity ConvertEntity(CadEntity entity, double scale, Point3 origin, bool visualArabic) => entity with
    {
        Points = entity.Points.Select(p => ConvertPoint(p, scale, origin)).ToArray(),
        RadiusMm = entity.RadiusMm * scale,
        Text = entity.Text is null ? null : ArabicTextNormalizer.Normalize(entity.Text, visualArabic),
        Attributes = entity.Attributes?.Select(a => NormalizeTag(a, visualArabic)).ToArray(),
    };

    private static CadBlockTag NormalizeTag(CadBlockTag tag, bool visualArabic) =>
        tag with { Value = ArabicTextNormalizer.Normalize(tag.Value, visualArabic) };

    private static Point3 ConvertPoint(Point3 point, double scale, Point3 origin) =>
        new(point.X * scale - origin.X, point.Y * scale - origin.Y, point.Z * scale - origin.Z);
}
