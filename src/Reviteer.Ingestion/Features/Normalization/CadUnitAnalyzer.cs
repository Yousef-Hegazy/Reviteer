using Reviteer.Contracts;

namespace Reviteer.Ingestion.Features.Normalization;

public sealed record CadUnitAnalysisResult(
    int InsUnits,
    string DetectedUnitLabel,
    double? InsUnitsScaleMm,
    CadUnitResolutionStatus Status,
    double? SuggestedMillimetersPerUnit,
    double EffectiveMillimetersPerUnit,
    string Evidence,
    IReadOnlyList<double> CandidateWidths,
    Point3? ExtentMin,
    Point3? ExtentMax,
    KnownDistanceCheck? KnownDistanceCheck,
    IReadOnlyList<string> BlockingReasons);

public static class CadUnitAnalyzer
{
    private const double KnownDistanceTolerancePercent = 2.0;
    private static readonly double[] MetricScales = [1, 10, 1000];

    public static (string Label, double? MillimetersPerUnit) GetInsUnitsInfo(int insUnits) => insUnits switch
    {
        0 => ("unitless", null),
        1 => ("in", 25.4),
        2 => ("ft", 304.8),
        3 => ("mi", 1_609_344),
        4 => ("mm", 1),
        5 => ("cm", 10),
        6 => ("m", 1000),
        7 => ("km", 1_000_000),
        8 => ("uin", 0.0000254),
        9 => ("mil", 0.0254),
        10 => ("yd", 914.4),
        11 => ("A", 1e-7),
        12 => ("nm", 1e-6),
        13 => ("um", 0.001),
        14 => ("dm", 100),
        15 => ("dam", 10_000),
        16 => ("hm", 100_000),
        17 => ("Gm", 1e12),
        18 => ("AU", 1.495978707e14),
        19 => ("ly", 9.4607304725808e18),
        20 => ("pc", 3.0856775814913673e19),
        21 => ("US ft", 304.8006096012192),
        22 => ("US in", 25.4000508001016),
        23 => ("US yd", 914.4018288036576),
        24 => ("US mi", 1_609_347.2186944373),
        _ => ("unknown", null)
    };

    public static (Point3? Min, Point3? Max) ComputeExtents(RawCadGraph rawGraph)
    {
        ArgumentNullException.ThrowIfNull(rawGraph);
        var blocksByName = rawGraph.Blocks.ToDictionary(b => b.Name, StringComparer.OrdinalIgnoreCase);
        var points = new List<Point3>();
        foreach (var e in rawGraph.Entities)
        {
            if (e.Type.Equals("INSERT", StringComparison.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrWhiteSpace(e.XrefPath)) continue;
                if (e.BlockName is null || !blocksByName.TryGetValue(e.BlockName, out var blk)) continue;
                if (!string.IsNullOrWhiteSpace(blk.XrefPath) || blk.Entities.Count == 0) continue;

                var p = e.Points.Count > 0 ? e.Points[0] : new Point3(0, 0, 0);
                var sx = e.Scale?.X is > 0 or < 0 ? e.Scale.X : 1;
                var sy = e.Scale?.Y is > 0 or < 0 ? e.Scale.Y : 1;
                var rad = (e.RotationDeg ?? 0) * Math.PI / 180.0;
                var cos = Math.Cos(rad) * sx;
                var sin = Math.Sin(rad) * sx;
                var nsin = -Math.Sin(rad) * sy;
                var ncos = Math.Cos(rad) * sy;
                var ox = blk.BasePoint?.X ?? 0;
                var oy = blk.BasePoint?.Y ?? 0;
                foreach (var child in blk.Entities)
                {
                    foreach (var cp in child.Points)
                    {
                        var lx = cp.X - ox;
                        var ly = cp.Y - oy;
                        points.Add(new Point3(p.X + cos * lx + nsin * ly, p.Y + sin * lx + ncos * ly, p.Z + cp.Z));
                    }
                }
                continue;
            }

            points.AddRange(e.Points);
        }

        if (points.Count == 0)
            return (null, null);

        return (
            new Point3(points.Min(p => p.X), points.Min(p => p.Y), points.Min(p => p.Z)),
            new Point3(points.Max(p => p.X), points.Max(p => p.Y), points.Max(p => p.Z)));
    }

    public static IReadOnlyList<double> ExtractCandidateWidthSamples(RawCadGraph rawGraph)
    {
        ArgumentNullException.ThrowIfNull(rawGraph);
        var widths = new List<double>();
        var blocksByName = rawGraph.Blocks.ToDictionary(b => b.Name, StringComparer.OrdinalIgnoreCase);

        foreach (var entity in rawGraph.Entities)
        {
            if (entity.Type.Equals("INSERT", StringComparison.OrdinalIgnoreCase) &&
                entity.BlockName is not null &&
                blocksByName.TryGetValue(entity.BlockName, out var block))
            {
                var nameHint = entity.BlockName + " " + entity.Layer;
                var looksLikeDoorWindowOrCol =
                    nameHint.Contains("DOOR", StringComparison.OrdinalIgnoreCase) ||
                    nameHint.Contains("WIN", StringComparison.OrdinalIgnoreCase) ||
                    nameHint.Contains("COL", StringComparison.OrdinalIgnoreCase) ||
                    nameHint.Contains("DR", StringComparison.OrdinalIgnoreCase);
                if (!looksLikeDoorWindowOrCol || block.Entities.Count > 20) continue;

                var pts = block.Entities.SelectMany(e => e.Points).ToArray();
                if (pts.Length < 2) continue;
                var sx = Math.Abs(entity.Scale?.X is > 0 or < 0 ? entity.Scale.X : 1);
                var sy = Math.Abs(entity.Scale?.Y is > 0 or < 0 ? entity.Scale.Y : 1);
                var spanX = (pts.Max(p => p.X) - pts.Min(p => p.X)) * sx;
                var spanY = (pts.Max(p => p.Y) - pts.Min(p => p.Y)) * sy;
                var span = Math.Max(spanX, spanY);
                if (double.IsFinite(span) && span > 0)
                    widths.Add(Math.Round(span, 4));
            }
        }

        return widths.Distinct().Order().Take(12).ToArray();
    }

    public static KnownDistanceCheck EvaluateKnownDistance(
        double measuredDrawingUnits,
        double knownDistanceMm,
        double activeScaleMmPerUnit,
        bool applyDerivedScale = false)
    {
        if (!double.IsFinite(measuredDrawingUnits) || measuredDrawingUnits <= 0)
            throw new ArgumentOutOfRangeException(nameof(measuredDrawingUnits), "Measured drawing units must be positive and finite.");
        if (!double.IsFinite(knownDistanceMm) || knownDistanceMm <= 0)
            throw new ArgumentOutOfRangeException(nameof(knownDistanceMm), "Known distance (mm) must be positive and finite.");

        var implied = knownDistanceMm / measuredDrawingUnits;
        var reference = double.IsFinite(activeScaleMmPerUnit) && activeScaleMmPerUnit > 0 ? activeScaleMmPerUnit : implied;
        var relErr = Math.Abs(implied - reference) / reference * 100.0;
        var passed = applyDerivedScale || relErr <= KnownDistanceTolerancePercent;
        return new KnownDistanceCheck(
            measuredDrawingUnits,
            knownDistanceMm,
            Math.Round(implied, 6),
            Math.Round(relErr, 3),
            passed,
            applyDerivedScale);
    }

    public static CadUnitAnalysisResult Analyze(
        RawCadGraph rawGraph,
        double? explicitMillimetersPerUnit = null,
        KnownDistanceCheck? knownDistanceCheck = null,
        bool confirmContradictoryUnits = false,
        IReadOnlyList<double>? explicitReferenceWidths = null)
    {
        ArgumentNullException.ThrowIfNull(rawGraph);
        var insUnits = rawGraph.SourceInsUnits ?? (string.Equals(rawGraph.Units, "mm", StringComparison.OrdinalIgnoreCase) ? 4 : 0);
        var (label, headerScale) = GetInsUnitsInfo(insUnits);
        var (extMin, extMax) = ComputeExtents(rawGraph);
        var samples = explicitReferenceWidths is { Count: > 0 }
            ? explicitReferenceWidths.Where(w => double.IsFinite(w) && w > 0).ToArray()
            : ExtractCandidateWidthSamples(rawGraph).ToArray();

        var spanUnits = extMin is not null && extMax is not null
            ? Math.Max(extMax.X - extMin.X, extMax.Y - extMin.Y)
            : 0;

        var suggestedScale = SuggestScale(samples, spanUnits, headerScale);
        var blocking = new List<string>();

        if (explicitMillimetersPerUnit is { } overrideScale)
        {
            if (!double.IsFinite(overrideScale) || overrideScale <= 0)
                throw new ArgumentOutOfRangeException(nameof(explicitMillimetersPerUnit), "Explicit scale must be positive and finite.");

            KnownDistanceCheck? evaluatedCheck = null;
            if (knownDistanceCheck is not null)
            {
                evaluatedCheck = EvaluateKnownDistance(
                    knownDistanceCheck.MeasuredDrawingUnits,
                    knownDistanceCheck.KnownDistanceMm,
                    overrideScale,
                    knownDistanceCheck.ApplyDerivedScale);
                if (evaluatedCheck.ApplyDerivedScale)
                {
                    return new(insUnits, label, headerScale, CadUnitResolutionStatus.KnownDistanceVerified,
                        suggestedScale, evaluatedCheck.ImpliedMillimetersPerUnit,
                        $"known-distance check ({evaluatedCheck.ImpliedMillimetersPerUnit:G6} mm/unit)",
                        samples, extMin, extMax, evaluatedCheck, blocking);
                }

                if (!evaluatedCheck.Passed)
                {
                    blocking.Add($"Known-distance check failed ({evaluatedCheck.RelativeErrorPercent:F1}% discrepancy vs {overrideScale:G6} mm/unit).");
                }
            }

            return new(insUnits, label, headerScale, CadUnitResolutionStatus.ExplicitOverride,
                suggestedScale, overrideScale, $"explicit scale ({overrideScale:G6} mm/unit)",
                samples, extMin, extMax, evaluatedCheck, blocking);
        }

        if (knownDistanceCheck is { ApplyDerivedScale: true } kdApply)
        {
            var evaluated = EvaluateKnownDistance(kdApply.MeasuredDrawingUnits, kdApply.KnownDistanceMm, headerScale ?? 1.0, applyDerivedScale: true);
            return new(insUnits, label, headerScale, CadUnitResolutionStatus.KnownDistanceVerified,
                suggestedScale, evaluated.ImpliedMillimetersPerUnit,
                $"known-distance check ({evaluated.ImpliedMillimetersPerUnit:G6} mm/unit)",
                samples, extMin, extMax, evaluated, blocking);
        }

        if (headerScale is null)
        {
            blocking.Add(suggestedScale is not null
                ? $"Drawing is unitless ($INSUNITS={insUnits}); select an explicit scale (suggested: {suggestedScale:G6} mm/unit) or run a known-distance check."
                : $"Drawing is unitless or uses unsupported units ($INSUNITS={insUnits}); enter an explicit scale or run a known-distance check.");

            var fallbackScale = suggestedScale ?? 1.0;
            KnownDistanceCheck? evaluated = knownDistanceCheck is null
                ? null
                : EvaluateKnownDistance(knownDistanceCheck.MeasuredDrawingUnits, knownDistanceCheck.KnownDistanceMm, fallbackScale);

            return new(insUnits, label, null, CadUnitResolutionStatus.UnitlessNeedsScale,
                suggestedScale, fallbackScale, "unitless (explicit scale required)",
                samples, extMin, extMax, evaluated, blocking);
        }

        var (hasConflict, conflictReason) = DetectContradiction(headerScale.Value, samples, spanUnits, suggestedScale);
        KnownDistanceCheck? checkResult = knownDistanceCheck is null
            ? null
            : EvaluateKnownDistance(knownDistanceCheck.MeasuredDrawingUnits, knownDistanceCheck.KnownDistanceMm, headerScale.Value);

        if (checkResult is not null && !checkResult.Passed)
        {
            blocking.Add($"Known-distance check failed ({checkResult.RelativeErrorPercent:F1}% discrepancy vs $INSUNITS {label} = {headerScale.Value:G6} mm/unit).");
            return new(insUnits, label, headerScale, CadUnitResolutionStatus.ContradictoryUnits,
                checkResult.ImpliedMillimetersPerUnit, headerScale.Value,
                $"$INSUNITS ({label}) conflicts with known-distance check",
                samples, extMin, extMax, checkResult, blocking);
        }

        if (hasConflict && !confirmContradictoryUnits)
        {
            blocking.Add(conflictReason!);
            return new(insUnits, label, headerScale, CadUnitResolutionStatus.ContradictoryUnits,
                suggestedScale, headerScale.Value, $"$INSUNITS ({label}) conflicts with geometry scale",
                samples, extMin, extMax, checkResult, blocking);
        }

        var finalStatus = checkResult is { Passed: true }
            ? CadUnitResolutionStatus.KnownDistanceVerified
            : CadUnitResolutionStatus.Verified;
        var evidence = checkResult is { Passed: true }
            ? $"$INSUNITS ({label}) verified by known-distance check"
            : samples.Length > 0
                ? $"$INSUNITS ({label}) verified by widths"
                : $"$INSUNITS ({label})";

        return new(insUnits, label, headerScale, finalStatus,
            suggestedScale, headerScale.Value, evidence,
            samples, extMin, extMax, checkResult, blocking);
    }

    private static double? SuggestScale(double[] samples, double spanUnits, double? headerScale)
    {
        if (samples.Length > 0)
        {
            var candidates = MetricScales
                .Where(s => samples.All(w => w * s >= 70 && w * s <= 1400))
                .Where(s => spanUnits <= 1.0 || (spanUnits * s >= 1_000 && spanUnits * s <= 10_000_000))
                .ToArray();
            if (candidates.Length == 1)
                return candidates[0];
        }

        if (spanUnits > 0)
        {
            var spanCandidates = MetricScales
                .Where(s => spanUnits * s >= 1_500 && spanUnits * s <= 1_000_000)
                .Where(s => headerScale is null || Math.Abs(s - headerScale.Value) > 1e-6)
                .ToArray();
            if (spanCandidates.Length == 1)
                return spanCandidates[0];
        }

        return null;
    }

    private static (bool HasConflict, string? Reason) DetectContradiction(
        double headerScale,
        double[] samples,
        double spanUnits,
        double? suggestedScale)
    {
        var headerSpanRealistic = spanUnits <= 1.0 || (spanUnits * headerScale >= 1_500 && spanUnits * headerScale <= 1_000_000);
        if (samples.Length > 0)
        {
            if (samples.All(w => w * headerScale < 70 || w * headerScale > 1400) &&
                (!headerSpanRealistic || suggestedScale is not null))
            {
                var suggestion = suggestedScale is not null ? $" Suggested scale: {suggestedScale:G6} mm/unit." : string.Empty;
                return (true, $"$INSUNITS scale ({headerScale:G6} mm/unit) conflicts with door/column block widths.{suggestion}");
            }
            return (false, null);
        }

        if (spanUnits > 1.0)
        {
            var spanMm = spanUnits * headerScale;
            if (spanMm < 500 || spanMm > 10_000_000)
            {
                var suggestion = suggestedScale is not null ? $" Suggested scale: {suggestedScale:G6} mm/unit." : string.Empty;
                return (true, $"$INSUNITS scale ({headerScale:G6} mm/unit) yields unrealistic drawing span ({spanMm:F0} mm).{suggestion}");
            }
        }

        return (false, null);
    }
}
