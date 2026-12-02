using Reviteer.Contracts;

namespace Reviteer.GeometryEngine.Features.MultiStoryStacking;

internal readonly record struct AlignmentTransform(double Cos, double Sin, double Tx, double Ty, double RotationDeg)
{
    public static AlignmentTransform Identity => new(1, 0, 0, 0, 0);

    public Point2 Apply(Point2 p)
    {
        PolygonGeometryHelper.ValidatePoint(p);
        return new Point2(Round(Cos * p.X - Sin * p.Y + Tx), Round(Sin * p.X + Cos * p.Y + Ty));
    }

    public Point3 Apply(Point3 p)
    {
        PolygonGeometryHelper.ValidatePoint(p);
        return new Point3(Round(Cos * p.X - Sin * p.Y + Tx), Round(Sin * p.X + Cos * p.Y + Ty), Round(p.Z));
    }

    public IReadOnlyList<Point2> ApplyRing(IReadOnlyList<Point2> points)
        => PolygonGeometryHelper.CanonicalRing(points.Select(Apply));

    public BoundarySegment ApplySegment(BoundarySegment seg)
        => new(Apply(seg.Start), Apply(seg.End));

    private static double Round(double v) => v == 0 ? 0 : Math.Round(v, 6);
}

internal sealed record AlignedFloorData(
    ResolvedFloor Resolved,
    AlignmentTransform Transform,
    FloorAlignmentReport Report,
    IReadOnlyList<GridLine> Grids,
    IReadOnlyList<WallElement> Walls,
    IReadOnlyList<OpeningElement> Openings,
    IReadOnlyList<FloorSlab> Slabs,
    IReadOnlyList<RoomElement> Rooms,
    IReadOnlyList<ColumnElement> Columns,
    IReadOnlyList<BeamElement> Beams,
    IReadOnlyList<StairElement> Stairs,
    IReadOnlyList<RampElement> Ramps,
    IReadOnlyList<CeilingElement> Ceilings,
    IReadOnlyList<RoofElement> ExplicitRoofs,
    IReadOnlyList<ShaftOpeningElement> ExplicitShafts,
    IReadOnlyList<IReadOnlyList<Point2>> ShaftFootprints,
    IReadOnlyList<BoundarySegment> ShaftEdges,
    IReadOnlyList<IReadOnlyList<Point2>> RoofFootprints,
    IReadOnlyList<BoundarySegment> RoofEdges,
    IReadOnlyList<BoundarySegment> SlabEdges,
    IReadOnlyList<BoundarySegment> ParapetEdges);

internal static class FloorAlignmentSolver
{
    public static (IReadOnlyList<AlignedFloorData> Floors, IReadOnlyList<GridLine> UnifiedGrids, IReadOnlyList<string> Warnings) Align(
        IReadOnlyList<ResolvedFloor> resolvedFloors,
        MultiStoryStackingOptions options,
        CancellationToken token)
    {
        var warnings = new List<string>();
        var refIndex = SelectReferenceFloorIndex(resolvedFloors, options.ReferenceLevelId);
        var refFloor = resolvedFloors[refIndex];
        var refCadGrids = FloorElementTransformer.ExtractCadGrids(refFloor.Input, token);
        var refGrids = FloorElementTransformer.MergeFloorGrids(refFloor.Input.Grids, refCadGrids);

        // Determine if the reference floor itself should be shifted to TargetBasePoint.
        var refTransform = AlignmentTransform.Identity;
        if (options.TargetBasePoint is { } targetBase)
        {
            if (refFloor.Input.BasePoint is { } refBase)
            {
                refTransform = CreateFromBasePoints(refBase, refFloor.Input.RotationDeg, targetBase);
            }
            else if (refFloor.Input.RotationDeg != 0)
            {
                refTransform = CreateFromBasePoints(new Point2(0, 0), refFloor.Input.RotationDeg, targetBase);
            }
        }

        var alignedRefGrids = refGrids.Select(g => FloorElementTransformer.TransformGrid(g, refTransform)).ToArray();
        var refIntersections = ComputeGridIntersections(alignedRefGrids);
        var targetRefBase = options.TargetBasePoint
            ?? (refFloor.Input.BasePoint is { } bp ? refTransform.Apply(bp) : null);

        var alignedFloors = new List<AlignedFloorData>(resolvedFloors.Count);
        for (var i = 0; i < resolvedFloors.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var rf = resolvedFloors[i];
            var floorGrids = FloorElementTransformer.MergeFloorGrids(
                rf.Input.Grids, FloorElementTransformer.ExtractCadGrids(rf.Input, token));

            AlignmentTransform transform;
            FloorAlignmentReport report;
            if (i == refIndex)
            {
                transform = refTransform;
                var method = refTransform == AlignmentTransform.Identity ? AlignmentMethod.Identity : AlignmentMethod.ExplicitBasePoint;
                report = new FloorAlignmentReport(rf.Level.Id, method, Round(transform.Tx), Round(transform.Ty),
                    Round(transform.RotationDeg), 0, alignedRefGrids.Length);
            }
            else
            {
                (transform, report) = ResolveTransform(rf, refFloor, refTransform, floorGrids, refIntersections, targetRefBase, options, out var alignWarning);
                if (!string.IsNullOrWhiteSpace(alignWarning))
                {
                    warnings.Add(alignWarning);
                }
                if (report.ResidualErrorMm > options.GridAlignmentToleranceMm && !report.IsAmbiguous)
                {
                    warnings.Add(
                        $"Level '{rf.Level.Id}' alignment residual ({report.ResidualErrorMm:F2} mm) exceeds tolerance ({options.GridAlignmentToleranceMm:F2} mm).");
                }
            }

            alignedFloors.Add(FloorElementTransformer.ApplyTransform(rf, floorGrids, transform, report, token));
        }

        var unifiedGrids = FloorElementTransformer.MergeUnifiedGrids(alignedFloors.SelectMany(f => f.Grids));
        return (alignedFloors, unifiedGrids, warnings);
    }

    private static int SelectReferenceFloorIndex(IReadOnlyList<ResolvedFloor> floors, string? referenceLevelId)
    {
        if (!string.IsNullOrWhiteSpace(referenceLevelId))
        {
            for (var i = 0; i < floors.Count; i++)
            {
                if (floors[i].Level.Id == referenceLevelId) return i;
            }
            throw new ArgumentException($"ReferenceLevelId '{referenceLevelId}' was not found in floor inputs.", nameof(referenceLevelId));
        }

        for (var i = 0; i < floors.Count; i++)
        {
            if (floors[i].Role == FloorRole.Ground) return i;
        }

        for (var i = 0; i < floors.Count; i++)
        {
            if (floors[i].Level.ElevationMm >= 0) return i;
        }

        return 0;
    }

    private static (AlignmentTransform Transform, FloorAlignmentReport Report) ResolveTransform(
        ResolvedFloor floor,
        ResolvedFloor refFloor,
        AlignmentTransform refTransform,
        IReadOnlyList<GridLine> floorGrids,
        IReadOnlyDictionary<(string A, string B), Point2> refIntersections,
        Point2? targetRefBase,
        MultiStoryStackingOptions options,
        out string? warning)
    {
        warning = null;
        var floorIntersections = ComputeGridIntersections(floorGrids);
        var matchedPairs = new List<(Point2 Source, Point2 Target)>();
        foreach (var (key, targetPt) in refIntersections)
        {
            if (floorIntersections.TryGetValue(key, out var sourcePt))
                matchedPairs.Add((sourcePt, targetPt));
        }

        if (matchedPairs.Count > 0)
        {
            var matchedNames = floorGrids.Select(g => g.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            var (transform, residual) = SolveRigidFromPairs(matchedPairs, floor.Input.RotationDeg, options.AllowGridRotation);
            var report = new FloorAlignmentReport(
                floor.Level.Id,
                AlignmentMethod.GridIntersection,
                Round(transform.Tx),
                Round(transform.Ty),
                Round(transform.RotationDeg),
                Round(residual),
                matchedNames,
                matchedPairs.Count,
                AlignmentEvidence: $"Matched {matchedPairs.Count} grid intersections across {matchedNames} grids.");
            return (transform, report);
        }

        if (ControlPointAlignmentHelper.TryResolveControlPointTransform(
                floor,
                refFloor,
                refTransform,
                options.AllowGridRotation,
                options.GridAlignmentToleranceMm,
                out var cpTransform,
                out var cpReport,
                out warning))
        {
            return (cpTransform, cpReport);
        }

        if (floor.Input.BasePoint is { } basePt)
        {
            var target = targetRefBase ?? new Point2(0, 0);
            var transform = CreateFromBasePoints(basePt, floor.Input.RotationDeg, target);
            var report = new FloorAlignmentReport(
                floor.Level.Id,
                AlignmentMethod.ExplicitBasePoint,
                Round(transform.Tx),
                Round(transform.Ty),
                Round(transform.RotationDeg),
                0,
                0);
            (report, warning) = ControlPointAlignmentHelper.ValidateFallbackReport(floor, refFloor, refTransform, transform, report);
            return (transform, report);
        }

        if (floor.Input.RotationDeg != 0)
        {
            var origin = targetRefBase ?? new Point2(0, 0);
            var transform = CreateFromBasePoints(new Point2(0, 0), floor.Input.RotationDeg, origin);
            var report = new FloorAlignmentReport(floor.Level.Id, AlignmentMethod.ExplicitBasePoint,
                Round(transform.Tx), Round(transform.Ty), Round(transform.RotationDeg), 0, 0);
            (report, warning) = ControlPointAlignmentHelper.ValidateFallbackReport(floor, refFloor, refTransform, transform, report);
            return (transform, report);
        }

        var idReport = new FloorAlignmentReport(floor.Level.Id, AlignmentMethod.Identity, 0, 0, 0, 0, 0);
        (idReport, warning) = ControlPointAlignmentHelper.ValidateFallbackReport(floor, refFloor, refTransform, AlignmentTransform.Identity, idReport);
        return (AlignmentTransform.Identity, idReport);
    }

    internal static AlignmentTransform CreateFromBasePoints(Point2 sourceBase, double sourceRotationDeg, Point2 targetBase)
    {
        PolygonGeometryHelper.ValidatePoint(sourceBase);
        PolygonGeometryHelper.ValidatePoint(targetBase);
        var rad = -sourceRotationDeg * Math.PI / 180.0;
        var cos = Math.Cos(rad);
        var sin = Math.Sin(rad);
        var tx = targetBase.X - (cos * sourceBase.X - sin * sourceBase.Y);
        var ty = targetBase.Y - (sin * sourceBase.X + cos * sourceBase.Y);
        return new AlignmentTransform(cos, sin, tx, ty, NormalizeAngleDeg(-sourceRotationDeg));
    }

    internal static (AlignmentTransform Transform, double ResidualMm) SolveRigidFromPairs(
        IReadOnlyList<(Point2 Source, Point2 Target)> pairs, double explicitRotationDeg, bool allowGridRotation)
    {
        var meanSx = pairs.Average(p => p.Source.X);
        var meanSy = pairs.Average(p => p.Source.Y);
        var meanTx = pairs.Average(p => p.Target.X);
        var meanTy = pairs.Average(p => p.Target.Y);

        var spread = pairs.Sum(p =>
            (p.Source.X - meanSx) * (p.Source.X - meanSx) +
            (p.Source.Y - meanSy) * (p.Source.Y - meanSy));

        double rad;
        if (allowGridRotation && spread > 1e-6)
        {
            double sumCos = 0;
            double sumSin = 0;
            foreach (var (s, t) in pairs)
            {
                var dsx = s.X - meanSx;
                var dsy = s.Y - meanSy;
                var dtx = t.X - meanTx;
                var dty = t.Y - meanTy;
                sumCos += dsx * dtx + dsy * dty;
                sumSin += dsx * dty - dsy * dtx;
            }
            rad = Math.Atan2(sumSin, sumCos);
        }
        else
        {
            rad = -explicitRotationDeg * Math.PI / 180.0;
        }

        var cos = Math.Cos(rad);
        var sin = Math.Sin(rad);
        var tx = meanTx - (cos * meanSx - sin * meanSy);
        var ty = meanTy - (sin * meanSx + cos * meanSy);
        var transform = new AlignmentTransform(cos, sin, tx, ty, NormalizeAngleDeg(rad * 180.0 / Math.PI));

        double maxErr = 0;
        foreach (var (s, t) in pairs)
        {
            var mapped = transform.Apply(s);
            var err = PolygonGeometryHelper.Hypot(mapped.X - t.X, mapped.Y - t.Y);
            if (err > maxErr) maxErr = err;
        }

        return (transform, maxErr);
    }

    private static Dictionary<(string A, string B), Point2> ComputeGridIntersections(IReadOnlyList<GridLine> grids)
    {
        var ordered = grids
            .OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(g => g.Name, StringComparer.Ordinal)
            .ToArray();
        var map = new Dictionary<(string A, string B), Point2>();

        for (var i = 0; i < ordered.Length; i++)
        {
            for (var j = i + 1; j < ordered.Length; j++)
            {
                var a = ordered[i];
                var b = ordered[j];
                if (string.Equals(a.Name, b.Name, StringComparison.OrdinalIgnoreCase)) continue;
                if (TryIntersectLines(a.Start, a.End, b.Start, b.End, out var pt))
                {
                    var key = (a.Name.ToUpperInvariant(), b.Name.ToUpperInvariant());
                    map.TryAdd(key, pt);
                }
            }
        }
        return map;
    }

    private static bool TryIntersectLines(Point2 a1, Point2 a2, Point2 b1, Point2 b2, out Point2 intersection)
    {
        var dax = a2.X - a1.X;
        var day = a2.Y - a1.Y;
        var dbx = b2.X - b1.X;
        var dby = b2.Y - b1.Y;
        var lenA = PolygonGeometryHelper.Hypot(dax, day);
        var lenB = PolygonGeometryHelper.Hypot(dbx, dby);
        var denom = dax * dby - day * dbx;
        if (lenA <= 1e-6 || lenB <= 1e-6 || Math.Abs(denom) <= 1e-4 * lenA * lenB)
        {
            intersection = default!;
            return false;
        }

        var t = ((b1.X - a1.X) * dby - (b1.Y - a1.Y) * dbx) / denom;
        intersection = new Point2(a1.X + t * dax, a1.Y + t * day);
        return true;
    }

    private static double NormalizeAngleDeg(double deg)
    {
        var normalized = deg % 360.0;
        if (normalized > 180.0) normalized -= 360.0;
        if (normalized <= -180.0) normalized += 360.0;
        return normalized == 0 ? 0 : normalized;
    }

    private static double Round(double v) => v == 0 ? 0 : Math.Round(v, 6);
}
