using Reviteer.Contracts;

namespace Reviteer.RevitBridge.Features.ModelBuilder;

public enum GeometrySanitizationFailure
{
    None = 0,
    NonFiniteCoordinates = 1,
    OutOfBounds = 2,
    ShortCurve = 3,
    DegenerateLoop = 4,
    SelfIntersectingLoop = 5,
    DuplicateWall = 6,
    OpeningExceedsHostWall = 7,
    InvalidDimensions = 8,
    InvalidOpeningHost = 9
}

public readonly record struct SanitizedPoint3Feet(double X, double Y, double Z);

public sealed record SanitizedPointResult(
    bool IsValid,
    SanitizedPoint3Feet Point,
    GeometrySanitizationFailure Reason,
    string? Warning);

public sealed record SanitizedLineResult(
    bool IsValid,
    SanitizedPoint3Feet Start,
    SanitizedPoint3Feet End,
    double LengthFeet,
    GeometrySanitizationFailure Reason,
    string? Warning);

public sealed record SanitizedLoopResult(
    bool IsValid,
    IReadOnlyList<SanitizedPoint3Feet> Vertices,
    double AreaSqFeet,
    GeometrySanitizationFailure Reason,
    string? Warning);

public sealed record SanitizedFloorLoopsResult(
    bool IsValid,
    SanitizedLoopResult OuterLoop,
    IReadOnlyList<SanitizedLoopResult> InnerOpenings,
    IReadOnlyList<string> Warnings);

public sealed record SanitizedOpeningPlacement(
    bool IsValid,
    double ProjectedXFeet,
    double ProjectedYFeet,
    double SillHeightFeet,
    bool WasClampedAlongWall,
    bool WasSillClamped,
    GeometrySanitizationFailure Reason,
    string? Warning);

public sealed record WallSegmentRecord(
    string Id,
    SanitizedPoint3Feet Start,
    SanitizedPoint3Feet End,
    double BaseElevationFeet,
    double TopElevationFeet);

/// <summary>
/// Pure, headless-testable geometry, extent, loop, wall-overlap, and hosted-opening sanitizer
/// enforcing Revit API curve tolerances, planarity, and 10-mile origin bounds.
/// </summary>
public sealed partial class RevitGeometrySanitizer
{
    public const double DefaultShortCurveToleranceFeet = 0.00256;
    public const double MinCurveFloorFeet = 0.004;
    public const double MaxExtentFromOriginFeet = 52_800.0;
    public const double MillimetresPerFoot = 304.8;
    public const double DefaultCornerMarginFeet = 0.05;

    private const double CollinearPerpToleranceFeet = 1e-5;
    private const double IntersectionEpsilon = 1e-9;

    public RevitGeometrySanitizer(double shortCurveToleranceFeet = DefaultShortCurveToleranceFeet)
    {
        ShortCurveToleranceFeet = double.IsFinite(shortCurveToleranceFeet) && shortCurveToleranceFeet > 0
            ? shortCurveToleranceFeet
            : DefaultShortCurveToleranceFeet;
        MinCurveLengthFeet = ComputeMinCurveLengthFeet(ShortCurveToleranceFeet);
    }

    public double ShortCurveToleranceFeet { get; }

    public double MinCurveLengthFeet { get; }

    public static double ComputeMinCurveLengthFeet(double shortCurveToleranceFeet = DefaultShortCurveToleranceFeet)
    {
        var safeTol = double.IsFinite(shortCurveToleranceFeet) && shortCurveToleranceFeet >= 0
            ? shortCurveToleranceFeet
            : DefaultShortCurveToleranceFeet;
        return Math.Max(safeTol * 1.25, MinCurveFloorFeet);
    }

    public static double MillimetresToFeet(double millimetres) => millimetres / MillimetresPerFoot;

    public static double FeetToMillimetres(double feet) => feet * MillimetresPerFoot;

    public static SanitizedPointResult ValidateElevationMm(double elevationMm, string? elementLabel = null)
    {
        var label = elementLabel ?? "element";
        if (!double.IsFinite(elevationMm))
        {
            return new(false, default, GeometrySanitizationFailure.NonFiniteCoordinates,
                $"Skipped {label}: Non-finite elevation ({elevationMm}).");
        }

        var elevFeet = MillimetresToFeet(elevationMm);
        if (Math.Abs(elevFeet) > MaxExtentFromOriginFeet)
        {
            return new(false, default, GeometrySanitizationFailure.OutOfBounds,
                $"Skipped {label}: Elevation {elevFeet:F1} ft exceeds Revit's 10-mile (52,800 ft) extent limit.");
        }

        return new(true, new SanitizedPoint3Feet(0, 0, elevFeet), GeometrySanitizationFailure.None, null);
    }

    public static SanitizedPointResult SanitizePointMm(
        Point2 pointMm,
        double targetElevationFeet = 0.0,
        string? elementLabel = null)
    {
        var label = elementLabel ?? "point";
        if (!double.IsFinite(pointMm.X) || !double.IsFinite(pointMm.Y) || !double.IsFinite(targetElevationFeet))
        {
            return new(false, default, GeometrySanitizationFailure.NonFiniteCoordinates,
                $"Skipped {label}: Non-finite coordinate ({pointMm.X}, {pointMm.Y}).");
        }

        var xFt = MillimetresToFeet(pointMm.X);
        var yFt = MillimetresToFeet(pointMm.Y);

        if (IsOutOfBounds(xFt, yFt, targetElevationFeet))
        {
            return new(false, default, GeometrySanitizationFailure.OutOfBounds,
                $"Skipped {label}: Coordinates ({xFt:F1}, {yFt:F1}) ft exceed Revit's 10-mile (52,800 ft) extent limit from Internal Origin.");
        }

        return new(true, new SanitizedPoint3Feet(xFt, yFt, targetElevationFeet), GeometrySanitizationFailure.None, null);
    }

    public SanitizedLineResult SanitizeLine(
        Point2 startMm,
        Point2 endMm,
        double targetElevationFeet = 0.0,
        string? elementLabel = null)
    {
        var label = elementLabel ?? "segment";
        var startResult = SanitizePointMm(startMm, targetElevationFeet, label);
        if (!startResult.IsValid)
        {
            return new(false, default, default, 0, startResult.Reason, startResult.Warning);
        }

        var endResult = SanitizePointMm(endMm, targetElevationFeet, label);
        if (!endResult.IsValid)
        {
            return new(false, default, default, 0, endResult.Reason, endResult.Warning);
        }

        var lengthFeet = Distance2D(startResult.Point, endResult.Point);
        if (lengthFeet <= MinCurveLengthFeet)
        {
            return new(false, startResult.Point, endResult.Point, lengthFeet, GeometrySanitizationFailure.ShortCurve,
                $"Skipped {label}: Short curve ({lengthFeet:F4} ft <= {MinCurveLengthFeet:F4} ft tolerance).");
        }

        return new(true, startResult.Point, endResult.Point, lengthFeet, GeometrySanitizationFailure.None, null);
    }

    public bool TryRegisterWall(
        string wallId,
        SanitizedPoint3Feet startFeet,
        SanitizedPoint3Feet endFeet,
        double baseElevationFeet,
        double topElevationFeet,
        ICollection<WallSegmentRecord> acceptedWalls,
        out string? warning)
    {
        ArgumentNullException.ThrowIfNull(acceptedWalls);

        var overlapTol = Math.Max(MinCurveLengthFeet, 0.01);
        var candidateLen = Distance2D(startFeet, endFeet);

        foreach (var existing in acceptedWalls)
        {
            if (!ElevationsOverlap(baseElevationFeet, topElevationFeet, existing.BaseElevationFeet, existing.TopElevationFeet, MinCurveLengthFeet))
            {
                continue;
            }

            if (IsNearSameSegment(startFeet, endFeet, existing.Start, existing.End, overlapTol)
                || IsCollinearOverlappingSegment(startFeet, endFeet, candidateLen, existing.Start, existing.End, overlapTol, MinCurveLengthFeet))
            {
                warning = $"Skipped wall {wallId}: Duplicate/overlapping wall segment with '{existing.Id}'.";
                return false;
            }
        }

        acceptedWalls.Add(new WallSegmentRecord(wallId, startFeet, endFeet, baseElevationFeet, topElevationFeet));
        warning = null;
        return true;
    }

    public SanitizedOpeningPlacement SanitizeOpeningPlacement(
        Point2 openingPositionMm,
        double openingWidthMm,
        double sillHeightMm,
        double wallStartXFt,
        double wallStartYFt,
        double wallEndXFt,
        double wallEndYFt,
        double wallHeightFeet,
        string? elementLabel = null)
    {
        var label = elementLabel ?? "opening";
        var posResult = SanitizePointMm(openingPositionMm, targetElevationFeet: 0.0, label);
        if (!posResult.IsValid)
        {
            return new(false, 0, 0, 0, false, false, posResult.Reason, posResult.Warning);
        }

        if (!double.IsFinite(openingWidthMm) || MillimetresToFeet(openingWidthMm) <= MinCurveLengthFeet)
        {
            return new(false, 0, 0, 0, false, false, GeometrySanitizationFailure.InvalidDimensions,
                $"Skipped {label}: Invalid opening width ({openingWidthMm} mm).");
        }

        var wallDx = wallEndXFt - wallStartXFt;
        var wallDy = wallEndYFt - wallStartYFt;
        var wallLen = Hypot(wallDx, wallDy);
        if (!double.IsFinite(wallLen) || wallLen <= MinCurveLengthFeet)
        {
            return new(false, 0, 0, 0, false, false, GeometrySanitizationFailure.ShortCurve,
                $"Skipped {label}: Host wall length is below Revit minimum curve tolerance.");
        }

        var openingWidthFt = MillimetresToFeet(openingWidthMm);
        if (openingWidthFt + MinCurveLengthFeet > wallLen)
        {
            return new(false, 0, 0, 0, false, false, GeometrySanitizationFailure.OpeningExceedsHostWall,
                $"Skipped {label}: Opening width ({openingWidthMm:0.##} mm) exceeds host wall length ({FeetToMillimetres(wallLen):0.##} mm).");
        }

        var ux = wallDx / wallLen;
        var uy = wallDy / wallLen;
        var tRaw = (posResult.Point.X - wallStartXFt) * ux + (posResult.Point.Y - wallStartYFt) * uy;

        var marginFt = Math.Min(DefaultCornerMarginFeet, Math.Max(0.0, (wallLen - openingWidthFt) * 0.49));
        var minDistFromEnd = openingWidthFt * 0.5 + marginFt;
        var tClamped = Math.Clamp(tRaw, minDistFromEnd, wallLen - minDistFromEnd);
        var wasClampedAlongWall = Math.Abs(tClamped - tRaw) > 1e-6;

        var projX = wallStartXFt + ux * tClamped;
        var projY = wallStartYFt + uy * tClamped;

        var (clampedSillFt, wasSillClamped, sillWarning) = ClampSillHeight(sillHeightMm, wallHeightFeet, label);

        var warningParts = new List<string>();
        if (wasClampedAlongWall)
        {
            warningParts.Add($"{label}: opening center clamped inward onto bounded host wall span.");
        }

        if (sillWarning is not null)
        {
            warningParts.Add(sillWarning);
        }

        return new(
            IsValid: true,
            ProjectedXFeet: projX,
            ProjectedYFeet: projY,
            SillHeightFeet: clampedSillFt,
            WasClampedAlongWall: wasClampedAlongWall,
            WasSillClamped: wasSillClamped,
            Reason: GeometrySanitizationFailure.None,
            Warning: warningParts.Count > 0 ? string.Join(" ", warningParts) : null);
    }

    public static (bool IsValid, string? Warning) ValidateOpeningHost(
        string openingTag,
        string openingId,
        string wallId,
        bool hostExists,
        bool isHostValid,
        bool isCurtainWall,
        bool hasBoundedCurve)
    {
        if (!hostExists || !isHostValid)
        {
            return (false, $"[{openingTag}] Skipped {openingId}: Host wall '{wallId}' was not created or is invalid.");
        }

        if (isCurtainWall)
        {
            return (false, $"[{openingTag}] Skipped {openingId}: Host wall '{wallId}' is a Curtain Wall and cannot host standard openings.");
        }

        if (!hasBoundedCurve)
        {
            return (false, $"[{openingTag}] Skipped {openingId}: Host wall '{wallId}' has no bounded LocationCurve.");
        }

        return (true, null);
    }

    private (double SillFeet, bool WasClamped, string? Warning) ClampSillHeight(
        double sillHeightMm,
        double wallHeightFeet,
        string label)
    {
        if (!double.IsFinite(sillHeightMm))
        {
            return (0.0, true, $"{label}: non-finite sill height clamped to 0.");
        }

        var sillFt = MillimetresToFeet(sillHeightMm);
        if (sillFt < 0.0)
        {
            return (0.0, true, $"{label}: negative sill height ({sillHeightMm:0.##} mm) clamped to 0.");
        }

        if (double.IsFinite(wallHeightFeet) && wallHeightFeet > MinCurveLengthFeet && sillFt >= wallHeightFeet)
        {
            var maxSillFt = Math.Max(0.0, wallHeightFeet - Math.Max(MinCurveLengthFeet, 0.1));
            return (maxSillFt, true, $"{label}: sill height ({sillHeightMm:0.##} mm) exceeded wall height; clamped to {FeetToMillimetres(maxSillFt):0.##} mm.");
        }

        return (sillFt, false, null);
    }

    private static double Hypot(double dx, double dy) => Math.Sqrt((dx * dx) + (dy * dy));

    private static bool IsOutOfBounds(double xFt, double yFt, double zFt)
        => Hypot(xFt, yFt) > MaxExtentFromOriginFeet || Math.Abs(zFt) > MaxExtentFromOriginFeet;

    private static double Distance2D(SanitizedPoint3Feet a, SanitizedPoint3Feet b)
        => Hypot(b.X - a.X, b.Y - a.Y);

    private static bool ElevationsOverlap(double minA, double maxA, double minB, double maxB, double minOverlap)
        => Math.Min(maxA, maxB) - Math.Max(minA, minB) > minOverlap;

    private static bool IsNearSameSegment(
        SanitizedPoint3Feet s1,
        SanitizedPoint3Feet e1,
        SanitizedPoint3Feet s2,
        SanitizedPoint3Feet e2,
        double tol)
        => (Distance2D(s1, s2) <= tol && Distance2D(e1, e2) <= tol)
           || (Distance2D(s1, e2) <= tol && Distance2D(e1, s2) <= tol);

    private static bool IsCollinearOverlappingSegment(
        SanitizedPoint3Feet candStart,
        SanitizedPoint3Feet candEnd,
        double candLen,
        SanitizedPoint3Feet existStart,
        SanitizedPoint3Feet existEnd,
        double tol,
        double minCurveLen)
    {
        var existLen = Distance2D(existStart, existEnd);
        if (existLen <= minCurveLen || candLen <= minCurveLen)
        {
            return false;
        }

        var ux = (existEnd.X - existStart.X) / existLen;
        var uy = (existEnd.Y - existStart.Y) / existLen;

        var perpStart = Math.Abs((candStart.X - existStart.X) * uy - (candStart.Y - existStart.Y) * ux);
        var perpEnd = Math.Abs((candEnd.X - existStart.X) * uy - (candEnd.Y - existStart.Y) * ux);
        if (perpStart > tol || perpEnd > tol)
        {
            return false;
        }

        var tStart = (candStart.X - existStart.X) * ux + (candStart.Y - existStart.Y) * uy;
        var tEnd = (candEnd.X - existStart.X) * ux + (candEnd.Y - existStart.Y) * uy;
        var overlapStart = Math.Max(0.0, Math.Min(tStart, tEnd));
        var overlapEnd = Math.Min(existLen, Math.Max(tStart, tEnd));
        var overlapLen = overlapEnd - overlapStart;

        return overlapLen > minCurveLen
               && (overlapLen >= candLen - tol || overlapLen / Math.Min(existLen, candLen) >= 0.95);
    }
}
