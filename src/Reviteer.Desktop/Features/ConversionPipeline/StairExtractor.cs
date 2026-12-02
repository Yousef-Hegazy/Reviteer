using System.Globalization;
using System.Text.RegularExpressions;
using Reviteer.Contracts;
using Reviteer.GeometryEngine.Features.WallCenterlines;

namespace Reviteer.Desktop.Features.ConversionPipeline;

internal sealed record StairSliceResult(
    IReadOnlyList<StairElement> Stairs,
    IReadOnlyList<string> Warnings,
    IReadOnlySet<string> DeviationEntityIds);

internal static partial class StairExtractor
{
    private const double MinTreadLengthMm = 700.0;
    private const double MaxTreadLengthMm = 2500.0;
    private const double MinTreadSpacingMm = 200.0;
    private const double MaxTreadSpacingMm = 380.0;
    private const double AngleToleranceRad = 3.0 * Math.PI / 180.0;
    private const double MinOverlapRatio = 0.60;
    private const double MaxFlightPairGapMm = 1500.0;
    private const double DefaultLandingDepthMm = 1200.0;

    [GeneratedRegex(@"(\d+)\s*(?:risers?|steps?|درجة|قائمة)", RegexOptions.IgnoreCase)]
    private static partial Regex RiserCountRegex();

    private sealed record TreadSegment(
        string EntityId,
        string Layer,
        bool IsExplicitStairLayer,
        Point2 Start,
        Point2 End,
        double LengthMm,
        double AngleRad,
        double AxisX,
        double AxisY,
        double NormalX,
        double NormalY,
        double TransverseMin,
        double TransverseMax,
        double LongitudinalPos);

    private sealed record FlightCandidate(
        IReadOnlyList<TreadSegment> Treads,
        double WidthMm,
        double TreadDepthMm,
        double AxisX,
        double AxisY,
        double NormalX,
        double NormalY,
        double TransverseMin,
        double TransverseMax,
        double LongMin,
        double LongMax,
        bool IsExplicitStairLayer);

    public static StairSliceResult Extract(
        IReadOnlyList<CadEntity> sliceEntities,
        Func<CadEntity, string> categorySelector,
        Func<CadEntity, Tier1Override?> overrideSelector,
        string levelId,
        string levelName,
        string? topLevelId,
        double? floorToFloorHeightMm,
        FirmProfileDefaults defaults,
        CancellationToken token)
    {
        var warnings = new List<string>();
        var deviationIds = new HashSet<string>(StringComparer.Ordinal);

        var treadSegments = new List<TreadSegment>();
        var stairTexts = new List<(Point2 Pos, string Text)>();

        foreach (var entity in sliceEntities)
        {
            token.ThrowIfCancellationRequested();
            var cat = categorySelector(entity);
            if (!string.IsNullOrWhiteSpace(entity.Text) && entity.Points.Count > 0)
            {
                stairTexts.Add((new Point2(entity.Points[0].X, entity.Points[0].Y), entity.Text));
            }

            var isExplicit = cat == "Stairs";
            if (!isExplicit && cat is not ("Review" or "Unmapped"))
            {
                continue;
            }

            if (entity.Type is not ("LINE" or "LWPOLYLINE" or "POLYLINE"))
            {
                if (isExplicit && entity.Type is not ("TEXT" or "MTEXT" or "ATTRIB"))
                {
                    warnings.Add($"Dropped entity {entity.Id} on layer '{entity.Layer}' (Stairs): Unsupported {entity.Type} geometry.");
                    deviationIds.Add(entity.Id);
                }

                continue;
            }

            foreach (var seg in CadCurveTessellator.ExtractSegments(entity))
            {
                var dx = seg.End.X - seg.Start.X;
                var dy = seg.End.Y - seg.Start.Y;
                var len = double.Hypot(dx, dy);
                if (len < MinTreadLengthMm || len > MaxTreadLengthMm)
                {
                    continue;
                }

                var ux = dx / len;
                var uy = dy / len;
                if (ux < 0 || (Math.Abs(ux) < 1e-6 && uy < 0))
                {
                    ux = -ux;
                    uy = -uy;
                }

                var angle = Math.Atan2(uy, ux);
                var nx = -uy;
                var ny = ux;
                var t0 = seg.Start.X * ux + seg.Start.Y * uy;
                var t1 = seg.End.X * ux + seg.End.Y * uy;
                var l0 = seg.Start.X * nx + seg.Start.Y * ny;

                treadSegments.Add(new TreadSegment(
                    entity.Id,
                    entity.Layer,
                    isExplicit,
                    seg.Start,
                    seg.End,
                    len,
                    angle,
                    ux,
                    uy,
                    nx,
                    ny,
                    Math.Min(t0, t1),
                    Math.Max(t0, t1),
                    l0));
            }
        }

        var flights = DetectFlights(treadSegments, token);
        if (flights.Count == 0)
        {
            return new StairSliceResult([], warnings, deviationIds);
        }

        var cores = GroupFlightsIntoCores(flights);
        var stairs = new List<StairElement>(cores.Count);

        for (var i = 0; i < cores.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var stair = BuildStairElement(
                cores[i],
                i + 1,
                levelId,
                levelName,
                topLevelId,
                floorToFloorHeightMm,
                stairTexts,
                overrideSelector,
                sliceEntities,
                defaults,
                warnings,
                deviationIds);
            stairs.Add(stair);
        }

        return new StairSliceResult(stairs, warnings, deviationIds);
    }

    private static List<FlightCandidate> DetectFlights(List<TreadSegment> segments, CancellationToken token)
    {
        var used = new bool[segments.Count];
        var flights = new List<FlightCandidate>();

        for (var i = 0; i < segments.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            if (used[i]) continue;

            var seed = segments[i];
            var group = new List<int> { i };

            for (var j = i + 1; j < segments.Count; j++)
            {
                if (used[j]) continue;
                var cand = segments[j];
                if (Math.Abs(seed.AngleRad - cand.AngleRad) > AngleToleranceRad) continue;
                if (Math.Abs(seed.LengthMm - cand.LengthMm) > 150.0) continue;

                var overlap = Math.Min(seed.TransverseMax, cand.TransverseMax) - Math.Max(seed.TransverseMin, cand.TransverseMin);
                var minLen = Math.Min(seed.LengthMm, cand.LengthMm);
                if (overlap < minLen * MinOverlapRatio) continue;

                group.Add(j);
            }

            if (group.Count < 4) continue;

            var ordered = group
                .Select(idx => (Idx: idx, Seg: segments[idx]))
                .OrderBy(x => x.Seg.LongitudinalPos)
                .ToList();

            // Filter into contiguous runs with uniform tread spacing (200..380 mm).
            var currentRun = new List<(int Idx, TreadSegment Seg)> { ordered[0] };
            for (var k = 1; k < ordered.Count; k++)
            {
                var gap = ordered[k].Seg.LongitudinalPos - currentRun[^1].Seg.LongitudinalPos;
                if (gap >= MinTreadSpacingMm && gap <= MaxTreadSpacingMm)
                {
                    currentRun.Add(ordered[k]);
                }
                else if (gap > 5.0)
                {
                    if (currentRun.Count >= 4)
                    {
                        flights.Add(CreateFlight(currentRun, used));
                    }
                    currentRun = [ordered[k]];
                }
            }

            if (currentRun.Count >= 4)
            {
                flights.Add(CreateFlight(currentRun, used));
            }
        }

        return flights;
    }

    private static FlightCandidate CreateFlight(List<(int Idx, TreadSegment Seg)> run, bool[] used)
    {
        foreach (var (idx, _) in run)
        {
            used[idx] = true;
        }

        var treads = run.Select(x => x.Seg).ToArray();
        var gaps = new List<double>(treads.Length - 1);
        for (var i = 1; i < treads.Length; i++)
        {
            gaps.Add(treads[i].LongitudinalPos - treads[i - 1].LongitudinalPos);
        }

        gaps.Sort();
        var treadDepth = gaps[gaps.Count / 2];
        var avgWidth = treads.Average(t => t.LengthMm);
        var first = treads[0];

        return new FlightCandidate(
            treads,
            Math.Round(avgWidth, 2),
            Math.Round(treadDepth, 2),
            first.AxisX,
            first.AxisY,
            first.NormalX,
            first.NormalY,
            treads.Min(t => t.TransverseMin),
            treads.Max(t => t.TransverseMax),
            treads[0].LongitudinalPos,
            treads[^1].LongitudinalPos,
            treads.All(t => t.IsExplicitStairLayer));
    }

    private static List<List<FlightCandidate>> GroupFlightsIntoCores(List<FlightCandidate> flights)
    {
        var used = new bool[flights.Count];
        var cores = new List<List<FlightCandidate>>();

        for (var i = 0; i < flights.Count; i++)
        {
            if (used[i]) continue;
            used[i] = true;
            var core = new List<FlightCandidate> { flights[i] };

            for (var j = i + 1; j < flights.Count; j++)
            {
                if (used[j]) continue;
                var f1 = flights[i];
                var f2 = flights[j];

                var dot = Math.Abs(f1.AxisX * f2.AxisX + f1.AxisY * f2.AxisY);
                if (dot < 0.99) continue;

                var transGap = Math.Max(0, Math.Max(f1.TransverseMin, f2.TransverseMin) - Math.Min(f1.TransverseMax, f2.TransverseMax));
                var longGap = Math.Max(0, Math.Max(f1.LongMin, f2.LongMin) - Math.Min(f1.LongMax, f2.LongMax));
                if (transGap <= MaxFlightPairGapMm && longGap <= MaxFlightPairGapMm)
                {
                    used[j] = true;
                    core.Add(f2);
                }
            }

            cores.Add(core.OrderBy(f => f.TransverseMin).ToList());
        }

        return cores;
    }

    private static StairElement BuildStairElement(
        List<FlightCandidate> core,
        int index,
        string levelId,
        string levelName,
        string? topLevelId,
        double? floorToFloorHeightMm,
        List<(Point2 Pos, string Text)> texts,
        Func<CadEntity, Tier1Override?> overrideSelector,
        IReadOnlyList<CadEntity> sliceEntities,
        FirmProfileDefaults defaults,
        List<string> warnings,
        HashSet<string> deviationIds)
    {
        var missingInputs = new List<string>();
        var sourceEntityIds = core.SelectMany(f => f.Treads.Select(t => t.EntityId)).Distinct(StringComparer.Ordinal).ToArray();
        var sourceLayers = core.SelectMany(f => f.Treads.Select(t => t.Layer)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var sourceLayer = sourceLayers.FirstOrDefault();

        if (core.Any(f => !f.IsExplicitStairLayer))
        {
            missingInputs.Add($"Inferred from unmapped layer '{sourceLayer}'; confirm layer mapping to Stairs.");
            foreach (var id in sourceEntityIds) deviationIds.Add(id);
        }

        var lead = core[0];
        var avgTreadDepth = Math.Round(core.Average(f => f.TreadDepthMm), 2);
        var avgWidth = Math.Round(core.Average(f => f.WidthMm), 2);

        // If a paired flight is cut (e.g. 4 treads vs 13 treads on Ground), mirror full run length.
        var maxLongSpan = core.Max(f => f.LongMax - f.LongMin);
        var globalLongMin = core.Min(f => f.LongMin);
        var globalLongMax = globalLongMin + maxLongSpan;
        var globalTransMin = core.Min(f => f.TransverseMin);
        var globalTransMax = core.Max(f => f.TransverseMax);

        var runs = new List<StairRunSpec>(core.Count);
        var landings = new List<StairLandingSpec>();

        if (core.Count == 2)
        {
            var f1 = core[0];
            var f2 = core[1];
            var f1Span = f1.LongMax - f1.LongMin;
            var f2Span = f2.LongMax - f2.LongMin;
            if (Math.Abs(f1Span - f2Span) > avgTreadDepth * 2.0)
            {
                missingInputs.Add("Paired stair flight appears truncated by plan cut line; mirrored full run length from adjacent flight.");
            }

            var riserPerFlight = Math.Max(f1.Treads.Count, f2.Treads.Count);
            var f1MidT = (f1.TransverseMin + f1.TransverseMax) * 0.5;
            var f2MidT = (f2.TransverseMin + f2.TransverseMax) * 0.5;

            Point2 ToWorld(double t, double l) => new(
                Math.Round(t * lead.AxisX + l * lead.NormalX, 3),
                Math.Round(t * lead.AxisY + l * lead.NormalY, 3));

            var totalRisers = riserPerFlight * 2;
            var halfHeight = floorToFloorHeightMm is > 0 ? floorToFloorHeightMm.Value * 0.5 : riserPerFlight * defaults.StairMaxRiserHeightMm;

            // Flight 1 runs +Normal from globalLongMin to globalLongMax; Flight 2 runs -Normal back to globalLongMin.
            runs.Add(new StairRunSpec(
                ToWorld(f1MidT, globalLongMin),
                ToWorld(f1MidT, globalLongMax),
                f1.WidthMm,
                riserPerFlight,
                0));
            runs.Add(new StairRunSpec(
                ToWorld(f2MidT, globalLongMax),
                ToWorld(f2MidT, globalLongMin),
                f2.WidthMm,
                riserPerFlight,
                Math.Round(halfHeight, 2)));

            var landingMinL = globalLongMax;
            var landingMaxL = globalLongMax + DefaultLandingDepthMm;
            landings.Add(new StairLandingSpec(
                [
                    ToWorld(globalTransMin, landingMinL),
                    ToWorld(globalTransMax, landingMinL),
                    ToWorld(globalTransMax, landingMaxL),
                    ToWorld(globalTransMin, landingMaxL)
                ],
                Math.Round(halfHeight, 2),
                defaults.StairLandingThicknessMm));

            missingInputs.Add("Missing up/down direction arrow; assumed U-turn flight sequence.");
            missingInputs.Add("Using profile default landing thickness.");
        }
        else
        {
            foreach (var f in core)
            {
                var midT = (f.TransverseMin + f.TransverseMax) * 0.5;
                Point2 ToWorld(double t, double l) => new(
                    Math.Round(t * f.AxisX + l * f.NormalX, 3),
                    Math.Round(t * f.AxisY + l * f.NormalY, 3));
                runs.Add(new StairRunSpec(ToWorld(midT, f.LongMin), ToWorld(midT, f.LongMax), f.WidthMm, f.Treads.Count, 0));
            }
        }

        var computedTotalRisers = runs.Sum(r => r.RiserCount);
        var coreCenter = new Point2(
            ((globalTransMin + globalTransMax) * 0.5) * lead.AxisX + ((globalLongMin + globalLongMax) * 0.5) * lead.NormalX,
            ((globalTransMin + globalTransMax) * 0.5) * lead.AxisY + ((globalLongMin + globalLongMax) * 0.5) * lead.NormalY);

        var hasRiserText = texts.Any(t =>
            double.Hypot(t.Pos.X - coreCenter.X, t.Pos.Y - coreCenter.Y) <= 5000.0 &&
            RiserCountRegex().IsMatch(t.Text));
        if (!hasRiserText)
        {
            missingInputs.Add("Missing explicit riser count/height annotation; derived from tread count and storey height.");
        }

        double riserHeightMm;
        if (string.IsNullOrWhiteSpace(topLevelId) || floorToFloorHeightMm is not > 0)
        {
            riserHeightMm = defaults.StairMaxRiserHeightMm;
            missingInputs.Add("Missing top level or storey height evidence; using profile default riser height.");
        }
        else
        {
            riserHeightMm = Math.Round(floorToFloorHeightMm.Value / Math.Max(1, computedTotalRisers), 2);
            if (riserHeightMm > defaults.StairMaxRiserHeightMm)
            {
                missingInputs.Add($"Computed riser height ({riserHeightMm:F1} mm) exceeds profile max ({defaults.StairMaxRiserHeightMm:F1} mm).");
            }
        }

        var boundaryMaxL = core.Count == 2 ? globalLongMax + DefaultLandingDepthMm : globalLongMax;
        var boundary = new[]
        {
            new Point2(Math.Round(globalTransMin * lead.AxisX + globalLongMin * lead.NormalX, 3), Math.Round(globalTransMin * lead.AxisY + globalLongMin * lead.NormalY, 3)),
            new Point2(Math.Round(globalTransMax * lead.AxisX + globalLongMin * lead.NormalX, 3), Math.Round(globalTransMax * lead.AxisY + globalLongMin * lead.NormalY, 3)),
            new Point2(Math.Round(globalTransMax * lead.AxisX + boundaryMaxL * lead.NormalX, 3), Math.Round(globalTransMax * lead.AxisY + boundaryMaxL * lead.NormalY, 3)),
            new Point2(Math.Round(globalTransMin * lead.AxisX + boundaryMaxL * lead.NormalX, 3), Math.Round(globalTransMin * lead.AxisY + boundaryMaxL * lead.NormalY, 3))
        };

        var familyOverride = sliceEntities
            .Where(e => sourceEntityIds.Contains(e.Id, StringComparer.Ordinal))
            .Select(overrideSelector)
            .FirstOrDefault(o => o is not null);

        foreach (var missing in missingInputs)
        {
            warnings.Add($"[Stairs] {levelName} stair #{index}: {missing}");
        }

        return new StairElement(
            Id: $"stair-{levelId}-{index:D2}",
            LevelId: levelId,
            Boundary: boundary,
            WidthMm: avgWidth,
            RiserHeightMm: riserHeightMm,
            TreadDepthMm: avgTreadDepth,
            RiserCount: computedTotalRisers)
        {
            TopLevelId = topLevelId,
            FamilyName = familyOverride?.Family,
            SourceLayer = sourceLayer,
            Runs = runs,
            Landings = landings,
            SourceEntityIds = sourceEntityIds,
            MissingInputs = missingInputs
        };
    }
}
