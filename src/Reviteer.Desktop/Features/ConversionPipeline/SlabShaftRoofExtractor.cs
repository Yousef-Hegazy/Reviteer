using System.Globalization;
using System.Text.RegularExpressions;
using Reviteer.Contracts;
using Reviteer.Desktop.Features.RevitIpc;
using Reviteer.GeometryEngine.Features.MultiStoryStacking;
using Reviteer.GeometryEngine.Features.WallCenterlines;
using MultiSeg = Reviteer.GeometryEngine.Features.MultiStoryStacking.BoundarySegment;
using SingleSeg = Reviteer.GeometryEngine.Features.SingleFloorModel.BoundarySegment;

namespace Reviteer.Desktop.Features.ConversionPipeline;

internal sealed record SlabShaftRoofSliceResult(
    IReadOnlyList<SingleSeg> SlabEdges,
    IReadOnlyList<IReadOnlyList<Point2>> ShaftFootprints,
    IReadOnlyList<RoofElement> ExplicitRoofs,
    IReadOnlyList<string> Warnings,
    IReadOnlySet<string> DeviationEntityIds);

internal static partial class SlabShaftRoofExtractor
{
    private const double SegmentMatchToleranceMm = 5.0;

    [GeneratedRegex(@"(?:slope|ميل|ميول)?\s*[:=]?\s*(\d+(?:\.\d+)?)\s*%", RegexOptions.IgnoreCase)]
    private static partial Regex PercentSlopeRegex();

    [GeneratedRegex(@"(?:slope|ميل|ميول)?\s*[:=]?\s*1\s*[:/]\s*(\d+(?:\.\d+)?)", RegexOptions.IgnoreCase)]
    private static partial Regex RatioSlopeRegex();

    public static SlabShaftRoofSliceResult Extract(
        IReadOnlyList<CadEntity> sliceEntities,
        Func<CadEntity, string> categorySelector,
        Func<CadEntity, Tier1Override?> overrideSelector,
        string levelId,
        string levelName,
        FloorRole floorRole,
        FirmProfileDefaults defaults,
        CancellationToken token)
    {
        var warnings = new List<string>();
        var deviationIds = new HashSet<string>(StringComparer.Ordinal);

        var slabEntities = new List<(CadEntity Entity, IReadOnlyList<MultiSeg> Segments)>();
        var shaftEntities = new List<(CadEntity Entity, IReadOnlyList<MultiSeg> Segments)>();
        var roofEntities = new List<(CadEntity Entity, IReadOnlyList<MultiSeg> Segments)>();

        foreach (var entity in sliceEntities)
        {
            token.ThrowIfCancellationRequested();
            var cat = categorySelector(entity);
            if (cat is not ("Slabs" or "Shafts" or "Roofs"))
            {
                continue;
            }

            if (!IsBoundaryEntity(entity))
            {
                if (!IsAnnotationOrTextType(entity.Type))
                {
                    warnings.Add($"Dropped entity {entity.Id} on layer '{entity.Layer}' ({cat}): Unsupported or non-boundary {entity.Type} geometry.");
                    deviationIds.Add(entity.Id);
                }

                continue;
            }

            var segs = CadCurveTessellator.ExtractSegments(entity)
                .Select(s => new MultiSeg(s.Start, s.End))
                .ToArray();
            if (segs.Length == 0)
            {
                warnings.Add($"Dropped entity {entity.Id} on layer '{entity.Layer}' ({cat}): Unsupported or degenerate {cat} boundary ({entity.Type}).");
                deviationIds.Add(entity.Id);
                continue;
            }

            switch (cat)
            {
                case "Slabs": slabEntities.Add((entity, segs)); break;
                case "Shafts": shaftEntities.Add((entity, segs)); break;
                case "Roofs": roofEntities.Add((entity, segs)); break;
            }
        }

        // 1. Slabs: polygonize to verify closed loops and detect unclosed/dropped slab linework.
        var allSlabSegs = slabEntities.SelectMany(x => x.Segments).ToArray();
        var slabPolys = PolygonGeometryHelper.PolygonizeWithHoles(allSlabSegs, token);
        FlagUnmatchedEntities(slabEntities, slabPolys.SelectMany(p => p.Holes.Prepend(p.Exterior)).ToArray(), "Slabs", warnings, deviationIds);

        // 2. Shafts: polygonize + union, flag unclosed/open linework (e.g. 3-line canopy or stray lines).
        var allShaftSegs = shaftEntities.SelectMany(x => x.Segments).ToArray();
        var rawShaftPolys = PolygonGeometryHelper.PolygonizeWithHoles(allShaftSegs, token).Select(p => p.Exterior).ToArray();
        var shaftFootprints = rawShaftPolys.Length > 0
            ? PolygonGeometryHelper.UnionPolygons(rawShaftPolys, token)
            : [];
        FlagUnmatchedEntities(shaftEntities, shaftFootprints, "Shafts", warnings, deviationIds);

        // 3. Roofs: polygonize, preserve inner loops, match evidenced slope/thickness/offset, flag missing evidence.
        var allRoofSegs = roofEntities.SelectMany(x => x.Segments).ToArray();
        var roofPolys = PolygonGeometryHelper.PolygonizeWithHoles(allRoofSegs, token);
        var roofRings = roofPolys.SelectMany(p => p.Holes.Prepend(p.Exterior)).ToArray();
        FlagUnmatchedEntities(roofEntities, roofRings, "Roofs", warnings, deviationIds);

        var textEntities = sliceEntities
            .Where(e => IsAnnotationOrTextType(e.Type) && !string.IsNullOrWhiteSpace(e.Text) && e.Points.Count > 0)
            .ToArray();

        var explicitRoofs = new List<RoofElement>(roofPolys.Count);
        foreach (var poly in roofPolys)
        {
            token.ThrowIfCancellationRequested();
            var matchingEntities = FindContributingEntities(roofEntities, poly.Exterior);
            var primaryOverride = matchingEntities
                .Select(overrideSelector)
                .FirstOrDefault(o => o is not null);

            var thicknessMm = primaryOverride is { HeightMm: > 0 } ? primaryOverride.HeightMm : defaults.RoofSlabThicknessMm;
            var heightOffsetMm = primaryOverride is not null && double.IsFinite(primaryOverride.SillMm) ? primaryOverride.SillMm : 0.0;
            var evidencedSlope = FindEvidencedSlopePercent(poly.Exterior, textEntities);
            var hasConfirmedSlope = evidencedSlope.HasValue;
            var slopePercent = evidencedSlope ?? 0.0;

            if (!hasConfirmedSlope)
            {
                warnings.Add($"[Roofs] Roof boundary on level '{levelName}' has no evidenced slope annotation; keeping flat (0%) pending review.");
                foreach (var me in matchingEntities)
                {
                    deviationIds.Add(me.Id);
                }
            }

            explicitRoofs.Add(new RoofElement(string.Empty, levelId, poly.Exterior, thicknessMm, slopePercent)
            {
                HeightOffsetMm = heightOffsetMm,
                FamilyName = primaryOverride?.Family,
                InnerBoundaries = poly.Holes,
                HasConfirmedSlope = hasConfirmedSlope
            });
        }

        if (floorRole is FloorRole.Roof && explicitRoofs.Count == 0 && slabPolys.Count == 0)
        {
            warnings.Add($"[Roofs] Level '{levelName}' (Roof) has no explicit roof or slab boundary; skipping auto-generated roof pending review.");
        }

        return new SlabShaftRoofSliceResult(
            allSlabSegs.Select(s => new SingleSeg(s.Start, s.End)).ToArray(),
            shaftFootprints,
            explicitRoofs,
            warnings,
            deviationIds);
    }

    private static bool IsAnnotationOrTextType(string type) =>
        type.Equals("TEXT", StringComparison.OrdinalIgnoreCase)
        || type.Equals("MTEXT", StringComparison.OrdinalIgnoreCase)
        || type.Equals("ATTRIB", StringComparison.OrdinalIgnoreCase)
        || type.Equals("DIMENSION", StringComparison.OrdinalIgnoreCase)
        || type.Equals("LEADER", StringComparison.OrdinalIgnoreCase)
        || type.Equals("MLEADER", StringComparison.OrdinalIgnoreCase)
        || type.Equals("POINT", StringComparison.OrdinalIgnoreCase);

    private static bool IsBoundaryEntity(CadEntity entity)
    {
        if (IsAnnotationOrTextType(entity.Type) || entity.Type.Equals("INSERT", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return true;
    }

    private static void FlagUnmatchedEntities(
        List<(CadEntity Entity, IReadOnlyList<MultiSeg> Segments)> entities,
        IReadOnlyList<IReadOnlyList<Point2>> rings,
        string category,
        List<string> warnings,
        HashSet<string> deviationIds)
    {
        foreach (var (entity, segs) in entities)
        {
            var matched = rings.Count > 0 && segs.Any(seg =>
            {
                var mid = new Point2((seg.Start.X + seg.End.X) / 2.0, (seg.Start.Y + seg.End.Y) / 2.0);
                return rings.Any(ring => DistanceToRingEdges(mid, ring) <= SegmentMatchToleranceMm);
            });

            if (!matched)
            {
                warnings.Add($"Dropped entity {entity.Id} on layer '{entity.Layer}' ({category}): Open, unclosed, or degenerate {category} boundary ({entity.Type}).");
                deviationIds.Add(entity.Id);
            }
        }
    }

    private static List<CadEntity> FindContributingEntities(
        List<(CadEntity Entity, IReadOnlyList<MultiSeg> Segments)> entities,
        IReadOnlyList<Point2> ring)
    {
        var result = new List<CadEntity>();
        foreach (var (entity, segs) in entities)
        {
            if (segs.Any(seg =>
            {
                var mid = new Point2((seg.Start.X + seg.End.X) / 2.0, (seg.Start.Y + seg.End.Y) / 2.0);
                return DistanceToRingEdges(mid, ring) <= SegmentMatchToleranceMm;
            }))
            {
                result.Add(entity);
            }
        }

        return result;
    }

    private static double? FindEvidencedSlopePercent(IReadOnlyList<Point2> ring, CadEntity[] textEntities)
    {
        if (ring.Count < 3 || textEntities.Length == 0)
        {
            return null;
        }

        var minX = ring.Min(p => p.X) - 1500.0;
        var maxX = ring.Max(p => p.X) + 1500.0;
        var minY = ring.Min(p => p.Y) - 1500.0;
        var maxY = ring.Max(p => p.Y) + 1500.0;

        foreach (var textEntity in textEntities)
        {
            var pt = textEntity.Points[0];
            if (pt.X < minX || pt.X > maxX || pt.Y < minY || pt.Y > maxY)
            {
                continue;
            }

            var txt = textEntity.Text!;
            var pctMatch = PercentSlopeRegex().Match(txt);
            if (pctMatch.Success && double.TryParse(pctMatch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var pct) && pct is >= 0 and <= 100)
            {
                return pct;
            }

            var ratioMatch = RatioSlopeRegex().Match(txt);
            if (ratioMatch.Success && double.TryParse(ratioMatch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var run) && run > 0)
            {
                return Math.Round(100.0 / run, 4);
            }
        }

        return null;
    }

    private static double DistanceToRingEdges(Point2 pt, IReadOnlyList<Point2> ring)
    {
        var best = double.PositiveInfinity;
        for (var i = 0; i < ring.Count; i++)
        {
            var a = ring[i];
            var b = ring[(i + 1) % ring.Count];
            var dx = b.X - a.X;
            var dy = b.Y - a.Y;
            var lenSq = dx * dx + dy * dy;
            var t = lenSq == 0 ? 0 : Math.Clamp(((pt.X - a.X) * dx + (pt.Y - a.Y) * dy) / lenSq, 0, 1);
            var dist = Math.Sqrt(Math.Pow(pt.X - a.X - t * dx, 2) + Math.Pow(pt.Y - a.Y - t * dy, 2));
            if (dist < best)
            {
                best = dist;
            }
        }

        return best;
    }
}
