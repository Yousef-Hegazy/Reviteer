using Reviteer.Contracts;

namespace Reviteer.Ingestion.Features.Normalization;

/// <summary>
/// Reversible coordinate transformation between source CAD drawing units and canonical millimeters.
/// Forward: P_mm = R(RotationDeg) * (P_raw * MillimetersPerUnit - SourceOriginMm) + TargetOffsetMm.
/// </summary>
public static class CadCoordinateTransform
{
    public static CadTransformSpec Identity { get; } =
        new(1.0, new(0, 0, 0), new(0, 0, 0), 0.0, false, 4, "identity");

    public static Point3 Apply(CadTransformSpec spec, Point3 rawDrawingPoint)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ValidateScale(spec.MillimetersPerUnit);
        var scaled = new Point3(
            rawDrawingPoint.X * spec.MillimetersPerUnit,
            rawDrawingPoint.Y * spec.MillimetersPerUnit,
            rawDrawingPoint.Z * spec.MillimetersPerUnit);
        return ApplyToMm(spec, scaled);
    }

    public static Point3 Invert(CadTransformSpec spec, Point3 canonicalMm)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ValidateScale(spec.MillimetersPerUnit);
        var unscaledMm = InvertFromMm(spec, canonicalMm);
        return new Point3(
            CleanZero(unscaledMm.X / spec.MillimetersPerUnit),
            CleanZero(unscaledMm.Y / spec.MillimetersPerUnit),
            CleanZero(unscaledMm.Z / spec.MillimetersPerUnit));
    }

    public static Point3 ApplyToMm(CadTransformSpec spec, Point3 mmPoint)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var dx = mmPoint.X - spec.SourceOriginMm.X;
        var dy = mmPoint.Y - spec.SourceOriginMm.Y;
        var dz = mmPoint.Z - spec.SourceOriginMm.Z;
        var rad = spec.RotationDeg * Math.PI / 180.0;
        var cos = Math.Cos(rad);
        var sin = Math.Sin(rad);
        return new Point3(
            CleanZero(cos * dx - sin * dy + spec.TargetOffsetMm.X),
            CleanZero(sin * dx + cos * dy + spec.TargetOffsetMm.Y),
            CleanZero(dz + spec.TargetOffsetMm.Z));
    }

    public static Point3 InvertFromMm(CadTransformSpec spec, Point3 canonicalMm)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var rx = canonicalMm.X - spec.TargetOffsetMm.X;
        var ry = canonicalMm.Y - spec.TargetOffsetMm.Y;
        var rz = canonicalMm.Z - spec.TargetOffsetMm.Z;
        var rad = spec.RotationDeg * Math.PI / 180.0;
        var cos = Math.Cos(rad);
        var sin = Math.Sin(rad);
        var dx = cos * rx + sin * ry;
        var dy = -sin * rx + cos * ry;
        return new Point3(
            CleanZero(dx + spec.SourceOriginMm.X),
            CleanZero(dy + spec.SourceOriginMm.Y),
            CleanZero(rz + spec.SourceOriginMm.Z));
    }

    public static double ApplyAngleDeg(CadTransformSpec spec, double rawDeg)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return NormalizeAngleDeg(rawDeg + spec.RotationDeg);
    }

    public static double InvertAngleDeg(CadTransformSpec spec, double canonicalDeg)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return NormalizeAngleDeg(canonicalDeg - spec.RotationDeg);
    }

    public static CadEntity TransformEntityFromMm(CadEntity entity, CadTransformSpec spec)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(spec);
        var isArcOrCircle = entity.Type.Equals("ARC", StringComparison.OrdinalIgnoreCase);
        return entity with
        {
            Points = entity.Points.Select(p => ApplyToMm(spec, p)).ToArray(),
            StartAngleDeg = isArcOrCircle && entity.StartAngleDeg.HasValue
                ? ApplyAngleDeg(spec, entity.StartAngleDeg.Value)
                : entity.StartAngleDeg,
            EndAngleDeg = isArcOrCircle && entity.EndAngleDeg.HasValue
                ? ApplyAngleDeg(spec, entity.EndAngleDeg.Value)
                : entity.EndAngleDeg,
            RotationDeg = entity.RotationDeg.HasValue
                ? ApplyAngleDeg(spec, entity.RotationDeg.Value)
                : null,
            Attributes = entity.Attributes?.Select(a => a with
            {
                Position = a.Position is null ? null : ApplyToMm(spec, a.Position),
                RotationDeg = a.RotationDeg.HasValue ? ApplyAngleDeg(spec, a.RotationDeg.Value) : null
            }).ToArray()
        };
    }

    public static double NormalizeAngleDeg(double deg)
    {
        var norm = deg % 360.0;
        if (norm > 180.0) norm -= 360.0;
        if (norm <= -180.0) norm += 360.0;
        return CleanZero(norm);
    }

    private static void ValidateScale(double scale)
    {
        if (!double.IsFinite(scale) || scale <= 0)
            throw new ArgumentOutOfRangeException(nameof(scale), "Scale must be positive and finite.");
    }

    private static double CleanZero(double value) => Math.Abs(value) < 1e-12 ? 0 : value;
}
