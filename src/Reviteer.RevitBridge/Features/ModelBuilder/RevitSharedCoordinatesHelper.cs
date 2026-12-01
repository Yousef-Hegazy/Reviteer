#if REVIT_API_AVAILABLE
using Autodesk.Revit.DB;
using Reviteer.Contracts;

namespace Reviteer.RevitBridge.Features.ModelBuilder;

internal static class RevitSharedCoordinatesHelper
{
    public static void ApplySharedCoordinates(
        Document doc,
        Reviteer.Contracts.ProjectInfo? projectInfo,
        ICollection<string> warnings)
    {
        if (projectInfo is null)
        {
            return;
        }

        var hasOrigin = projectInfo.SharedOriginMm is not null &&
                        (Math.Abs(projectInfo.SharedOriginMm.X) > 1e-6 ||
                         Math.Abs(projectInfo.SharedOriginMm.Y) > 1e-6 ||
                         Math.Abs(projectInfo.SharedOriginMm.Z) > 1e-6);
        var hasRotation = Math.Abs(projectInfo.TrueNorthAngleDeg) > 1e-6;
        var hasBasePoint = projectInfo.ProjectBasePointMm is not null;
        var hasControlPoints = projectInfo.ControlPoints is { Count: > 0 };

        if (!hasOrigin && !hasRotation && !hasBasePoint && !hasControlPoints)
        {
            return;
        }

        var origin = projectInfo.SharedOriginMm ?? new Point3(0, 0, 0);
        if (!double.IsFinite(origin.X) || !double.IsFinite(origin.Y) || !double.IsFinite(origin.Z) ||
            !double.IsFinite(projectInfo.TrueNorthAngleDeg))
        {
            warnings.Add("[SharedCoordinates] Skipped non-finite shared coordinate origin or True North angle.");
            return;
        }

        using var tx = new Transaction(doc, "Reviteer shared coordinates");
        if (tx.Start() != TransactionStatus.Started)
        {
            throw new InvalidOperationException("Could not start shared coordinates transaction.");
        }

        var location = doc.ActiveProjectLocation;
        var current = location.GetProjectPosition(XYZ.Zero);

        var ewFt = UnitUtils.ConvertToInternalUnits(origin.X, UnitTypeId.Millimeters);
        var nsFt = UnitUtils.ConvertToInternalUnits(origin.Y, UnitTypeId.Millimeters);
        var elevFt = UnitUtils.ConvertToInternalUnits(origin.Z, UnitTypeId.Millimeters);
        var angleRad = projectInfo.TrueNorthAngleDeg * Math.PI / 180.0;

        var updated = new ProjectPosition(ewFt, nsFt, elevFt, angleRad);
        location.SetProjectPosition(XYZ.Zero, updated);

        if (projectInfo.ProjectBasePointMm is { } pbpMm &&
            double.IsFinite(pbpMm.X) && double.IsFinite(pbpMm.Y) && double.IsFinite(pbpMm.Z))
        {
            var pbp = BasePoint.GetProjectBasePoint(doc);
            if (pbp is not null && pbp.IsValidObject)
            {
                var targetXyz = new XYZ(
                    UnitUtils.ConvertToInternalUnits(pbpMm.X, UnitTypeId.Millimeters),
                    UnitUtils.ConvertToInternalUnits(pbpMm.Y, UnitTypeId.Millimeters),
                    UnitUtils.ConvertToInternalUnits(pbpMm.Z, UnitTypeId.Millimeters));
                var delta = targetXyz - pbp.Position;
                if (delta.GetLength() > 1e-6)
                {
                    ElementTransformUtils.MoveElement(doc, pbp.Id, delta);
                }
            }
        }

        tx.Commit();

        if (projectInfo.ControlPoints is { Count: > 0 } controlPoints)
        {
            var results = VerifyControlPoints(doc, controlPoints);
            foreach (var r in results.Where(r => !r.Passed))
            {
                warnings.Add(
                    $"[SharedCoordinates] Control point '{r.Name}' error {r.ErrorMm:F2} mm exceeds tolerance {r.ToleranceMm:F2} mm.");
            }
        }
    }

    public static (Point3? SharedOriginMm, double? TrueNorthAngleDeg, Point3? ProjectBasePointMm, Point3? SurveyPointMm) ReadDocumentCoordinates(Document doc)
    {
        var location = doc.ActiveProjectLocation;
        if (location is null)
        {
            return (null, null, null, null);
        }

        var originPos = location.GetProjectPosition(XYZ.Zero);
        var sharedOrigin = new Point3(
            ToMm(originPos.EastWest),
            ToMm(originPos.NorthSouth),
            ToMm(originPos.Elevation));
        var angleDeg = originPos.Angle * 180.0 / Math.PI;

        var pbp = BasePoint.GetProjectBasePoint(doc);
        var survey = BasePoint.GetSurveyPoint(doc);
        var pbpMm = pbp is { IsValidObject: true } ? ToPoint3Mm(pbp.SharedPosition) : null;
        var surveyMm = survey is { IsValidObject: true } ? ToPoint3Mm(survey.SharedPosition) : null;

        return (sharedOrigin, angleDeg, pbpMm, surveyMm);
    }

    public static IReadOnlyList<ControlPointVerificationResult> VerifyControlPoints(
        Document doc,
        IReadOnlyList<CoordinateControlPoint> controlPoints)
    {
        var location = doc.ActiveProjectLocation
            ?? throw new InvalidOperationException("ActiveProjectLocation is unavailable.");

        var results = new List<ControlPointVerificationResult>(controlPoints.Count);
        foreach (var cp in controlPoints)
        {
            var localXyz = new XYZ(
                UnitUtils.ConvertToInternalUnits(cp.LocalMm.X, UnitTypeId.Millimeters),
                UnitUtils.ConvertToInternalUnits(cp.LocalMm.Y, UnitTypeId.Millimeters),
                UnitUtils.ConvertToInternalUnits(cp.LocalMm.Z, UnitTypeId.Millimeters));

            var pos = location.GetProjectPosition(localXyz);
            var actual = new Point3(
                ToMm(pos.EastWest),
                ToMm(pos.NorthSouth),
                ToMm(pos.Elevation));

            var dx = actual.X - cp.SurveyMm.X;
            var dy = actual.Y - cp.SurveyMm.Y;
            var dz = actual.Z - cp.SurveyMm.Z;
            var error = Math.Sqrt(dx * dx + dy * dy + dz * dz);
            results.Add(new ControlPointVerificationResult(
                cp.Name,
                cp.SurveyMm,
                actual,
                Math.Round(error, 4),
                cp.ToleranceMm,
                error <= cp.ToleranceMm));
        }

        return results;
    }

    private static Point3 ToPoint3Mm(XYZ xyz) => new(ToMm(xyz.X), ToMm(xyz.Y), ToMm(xyz.Z));

    private static double ToMm(double feet) =>
        Math.Round(UnitUtils.ConvertFromInternalUnits(feet, UnitTypeId.Millimeters), 4);
}
#endif
