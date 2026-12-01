using System.Text;
using Reviteer.Contracts;
using Reviteer.GeometryEngine.Features.MultiStoryStacking;

namespace Reviteer.Desktop.Features.ConversionPipeline;

internal sealed record RegionRoleClassification(
    CadRegionRole Role,
    CadRegionRoleConfidence Confidence,
    string Evidence,
    string? UncertaintyReason,
    string? InferredLevelName,
    FloorRole? InferredFloorRole,
    string? PreferredTitleText);

internal static class CadRegionRoleClassifier
{
    private static readonly (string Token, string LevelName, FloorRole Role)[] ExplicitPlanTitles =
    [
        ("الدور الارضي", "Ground Floor", FloorRole.Ground),
        ("الطابق الارضي", "Ground Floor", FloorRole.Ground),
        ("مسقط الارضي", "Ground Floor", FloorRole.Ground),
        ("ground floor", "Ground Floor", FloorRole.Ground),
        ("ground plan", "Ground Floor", FloorRole.Ground),
        ("gf plan", "Ground Floor", FloorRole.Ground),
        ("level 00", "Ground Floor", FloorRole.Ground),
        ("level 0", "Ground Floor", FloorRole.Ground),

        ("الدور السفلي", "Basement", FloorRole.Basement),
        ("دور القبو", "Basement", FloorRole.Basement),
        ("دور البدروم", "Basement", FloorRole.Basement),
        ("القبو", "Basement", FloorRole.Basement),
        ("البدروم", "Basement", FloorRole.Basement),
        ("basement", "Basement", FloorRole.Basement),
        ("cellar", "Basement", FloorRole.Basement),

        ("الدور الاول", "First Floor", FloorRole.Typical),
        ("الطابق الاول", "First Floor", FloorRole.Typical),
        ("first floor", "First Floor", FloorRole.Typical),
        ("1st floor", "First Floor", FloorRole.Typical),
        ("level 01", "First Floor", FloorRole.Typical),
        ("level 1", "First Floor", FloorRole.Typical),

        ("الدور الثاني", "Second Floor", FloorRole.Typical),
        ("الطابق الثاني", "Second Floor", FloorRole.Typical),
        ("second floor", "Second Floor", FloorRole.Typical),
        ("2nd floor", "Second Floor", FloorRole.Typical),
        ("level 02", "Second Floor", FloorRole.Typical),
        ("level 2", "Second Floor", FloorRole.Typical),

        ("الدور الثالث", "Third Floor", FloorRole.Typical),
        ("الطابق الثالث", "Third Floor", FloorRole.Typical),
        ("third floor", "Third Floor", FloorRole.Typical),
        ("3rd floor", "Third Floor", FloorRole.Typical),
        ("level 03", "Third Floor", FloorRole.Typical),
        ("level 3", "Third Floor", FloorRole.Typical),

        ("الميزانين", "Mezzanine", FloorRole.Typical),
        ("mezzanine", "Mezzanine", FloorRole.Typical),

        ("الدور المتكرر", "Typical Floor", FloorRole.Typical),
        ("typical floor", "Typical Floor", FloorRole.Typical),

        ("الملحق العلوي", "Annex", FloorRole.Annex),
        ("ملحق علوي", "Annex", FloorRole.Annex),
        ("الدور الملحق", "Annex", FloorRole.Annex),
        ("السطح والملحق", "Annex", FloorRole.Annex),
        ("upper annex", "Annex", FloorRole.Annex),
        ("annex floor", "Annex", FloorRole.Annex),
        ("penthouse", "Annex", FloorRole.Annex),

        ("مخطط السطح", "Roof", FloorRole.Roof),
        ("دور السطح", "Roof", FloorRole.Roof),
        ("السطح", "Roof", FloorRole.Roof),
        ("roof plan", "Roof", FloorRole.Roof),
        ("roof", "Roof", FloorRole.Roof),
    ];

    private static readonly string[] GenericPlanTitles =
    [
        "floor plan", "مسقط افقي", "مخطط الدور", "plan"
    ];

    private static readonly string[] SectionElevationTokens =
    [
        "cross section", "longitudinal section", "section",
        "front elevation", "side elevation", "rear elevation", "elevations", "elevation", "datum",
        "مقطع", "قطاع", "واجهة", "واجهات", "الواجهة", "الواجهات",
        "الارتفاعات", "ارتفاعات", "الارتفعات", "ارتفعات", "مناسيب", "المناسيب"
    ];

    private static readonly string[] DetailTokens =
    [
        "wall detail", "section detail", "blowup", "blow-up", "detail", "تفصيل", "تفاصيل"
    ];

    private static readonly string[] ReferenceTokens =
    [
        "titleblock", "title block", "general notes", "keyplan", "key plan", "legend", "schedule", "reference",
        "جدول", "ملاحظات", "دليل"
    ];

    private static readonly string[] WallOrStructuralLayerTokens =
    [
        "wall", "col", "door", "win", "slab", "room", "struct", "arch", "جدار", "عمود", "باب", "شباك"
    ];

    private static readonly string[] RoomWordTokens =
    [
        "bedroom", "living", "kitchen", "bath", "toilet", "toi", "majlis", "dining", "laundry", "store", "lift", "elevator",
        "غرفة", "صالة", "مطبخ", "حمام", "مجلس", "طعام", "مستودع", "غسيل", "مصعد", "سائق", "خادمة", "ملابس"
    ];

    public static RegionRoleClassification Classify(
        CadSpatialRegion region,
        IReadOnlyList<CadEntity> regionEntities,
        CadFileRole fileRole,
        int totalRegions,
        CadRegionOverride? regionOverride)
    {
        var texts = CollectTexts(regionEntities);
        var (planTitleRaw, inferredLevel, inferredFloorRole) = ExtractPlanTitle(texts);
        var sectionElevTitle = ExtractMatchingTitle(texts, SectionElevationTokens);
        var detailTitle = ExtractMatchingTitle(texts, DetailTokens);
        var referenceTitle = ExtractMatchingTitle(texts, ReferenceTokens);

        var preferredTitle = planTitleRaw ?? sectionElevTitle ?? detailTitle ?? referenceTitle;

        if (regionOverride?.Role is { } explicitRole)
        {
            var overrideLevel = !string.IsNullOrWhiteSpace(regionOverride.LevelName)
                ? regionOverride.LevelName!.Trim()
                : inferredLevel;
            var overrideFloorRole = inferredFloorRole;
            if (!string.IsNullOrWhiteSpace(regionOverride.LevelName))
            {
                var (_, fromOverrideName, fromOverrideRole) = ExtractPlanTitle([regionOverride.LevelName!]);
                if (fromOverrideName is not null) overrideLevel = fromOverrideName;
                if (fromOverrideRole is not null) overrideFloorRole = fromOverrideRole;
            }

            return new RegionRoleClassification(
                explicitRole,
                CadRegionRoleConfidence.Confirmed,
                $"Role set to {explicitRole} by user override.",
                null,
                overrideLevel ?? regionOverride.LevelName,
                overrideFloorRole,
                preferredTitle);
        }

        var wallLayerCount = 0;
        var sectionLayerCount = 0;
        var detailLayerCount = 0;
        var referenceLayerCount = 0;
        var closedPolylines = 0;
        var inserts = 0;
        var geometryLines = 0;
        var lineEntities = new List<CadEntity>();

        foreach (var entity in regionEntities)
        {
            var layerNorm = NormalizeForMatch(entity.Layer);
            if (ContainsAnyToken(layerNorm, WallOrStructuralLayerTokens))
                wallLayerCount++;
            if (ContainsAnyToken(layerNorm, SectionElevationTokens))
                sectionLayerCount++;
            if (ContainsAnyToken(layerNorm, DetailTokens))
                detailLayerCount++;
            if (ContainsAnyToken(layerNorm, ReferenceTokens))
                referenceLayerCount++;

            if (entity.Type is "LWPOLYLINE" or "POLYLINE2D" or "POLYLINE3D")
            {
                geometryLines++;
                if (entity.IsClosed == true && entity.Points.Count >= 3)
                    closedPolylines++;
            }
            else if (entity.Type == "LINE")
            {
                geometryLines++;
                lineEntities.Add(entity);
            }
            else if (entity.Type is "ARC" or "CIRCLE")
            {
                geometryLines++;
            }
            else if (entity.Type == "INSERT")
            {
                inserts++;
            }
        }

        var parallelWallPairs = CountParallelWallPairs(lineEntities);
        var roomTextCount = texts.Count(t =>
        {
            var norm = NormalizeForMatch(t);
            return ContainsAnyToken(norm, RoomWordTokens);
        });

        var hasStrongPlanGeometry =
            wallLayerCount >= 4 ||
            parallelWallPairs >= 2 ||
            (closedPolylines + inserts >= 3 && geometryLines >= 10) ||
            roomTextCount >= 2;
        var isSparseNonPlan =
            wallLayerCount == 0 &&
            parallelWallPairs == 0 &&
            inserts == 0 &&
            closedPolylines == 0 &&
            roomTextCount == 0;

        var defaultPlanRole = fileRole == CadFileRole.FloorPlan || totalRegions > 1
            ? CadRegionRole.Storey
            : CadRegionRole.Building;

        // 1. Both explicit plan title and section/elevation title present -> conflicting signals (uncertain).
        if (planTitleRaw is not null && sectionElevTitle is not null)
        {
            var role = hasStrongPlanGeometry ? defaultPlanRole : CadRegionRole.SectionElevation;
            return new RegionRoleClassification(
                role,
                CadRegionRoleConfidence.Uncertain,
                $"Conflicting titles ('{planTitleRaw}' vs '{sectionElevTitle}'); {wallLayerCount} wall-layer entities, {parallelWallPairs} wall pairs, {roomTextCount} room labels.",
                $"Both floor-plan ('{planTitleRaw}') and section/elevation ('{sectionElevTitle}') titles appear in this region.",
                inferredLevel,
                inferredFloorRole,
                preferredTitle);
        }

        // 2. Explicit floor-plan title without conflicting section/elevation title.
        if (planTitleRaw is not null)
        {
            if (sectionLayerCount > 0 && sectionLayerCount >= Math.Max(4, wallLayerCount) && !hasStrongPlanGeometry)
            {
                return new RegionRoleClassification(
                    defaultPlanRole,
                    CadRegionRoleConfidence.Uncertain,
                    $"Plan title '{planTitleRaw}' found alongside {sectionLayerCount} section/elevation-layer entities without strong wall geometry.",
                    $"Plan title '{planTitleRaw}' conflicts with dominant section/elevation layers.",
                    inferredLevel,
                    inferredFloorRole,
                    preferredTitle);
            }

            if (!hasStrongPlanGeometry && geometryLines < 4)
            {
                return new RegionRoleClassification(
                    defaultPlanRole,
                    CadRegionRoleConfidence.Uncertain,
                    $"Plan title '{planTitleRaw}' found, but region has only {geometryLines} geometric entities.",
                    $"Plan title '{planTitleRaw}' has sparse supporting plan geometry.",
                    inferredLevel,
                    inferredFloorRole,
                    preferredTitle);
            }

            var cutNote = sectionLayerCount > 0 ? $" (ignored {sectionLayerCount} SECTION-layer cut entity)" : string.Empty;
            return new RegionRoleClassification(
                defaultPlanRole,
                CadRegionRoleConfidence.Confident,
                $"Plan title '{planTitleRaw}' + {wallLayerCount} wall/structural entities, {parallelWallPairs} wall pairs, {roomTextCount} room labels{cutNote}.",
                null,
                inferredLevel,
                inferredFloorRole,
                preferredTitle);
        }

        // 3. Explicit section/elevation title without floor-plan title.
        if (sectionElevTitle is not null)
        {
            if (hasStrongPlanGeometry && roomTextCount >= 2)
            {
                return new RegionRoleClassification(
                    CadRegionRole.SectionElevation,
                    CadRegionRoleConfidence.Uncertain,
                    $"Section/elevation title '{sectionElevTitle}' found alongside {wallLayerCount} wall entities and {roomTextCount} room labels.",
                    $"Title '{sectionElevTitle}' indicates elevation/section, but geometry contains {roomTextCount} room labels and {wallLayerCount} wall entities.",
                    null,
                    null,
                    preferredTitle);
            }

            return new RegionRoleClassification(
                CadRegionRole.SectionElevation,
                CadRegionRoleConfidence.Confident,
                $"Section/elevation title '{sectionElevTitle}' with {geometryLines} non-plan linework entities and {wallLayerCount} wall-layer entities.",
                null,
                null,
                null,
                preferredTitle);
        }

        // 4. Explicit detail or reference title.
        if (detailTitle is not null)
        {
            var uncertain = hasStrongPlanGeometry && roomTextCount >= 2;
            return new RegionRoleClassification(
                CadRegionRole.Detail,
                uncertain ? CadRegionRoleConfidence.Uncertain : CadRegionRoleConfidence.Confident,
                $"Detail title '{detailTitle}' with {geometryLines} geometric entities.",
                uncertain ? $"Detail title '{detailTitle}' conflicts with floor-plan room/wall geometry." : null,
                null,
                null,
                preferredTitle);
        }

        if (referenceTitle is not null)
        {
            var uncertain = hasStrongPlanGeometry && roomTextCount >= 2;
            return new RegionRoleClassification(
                CadRegionRole.Reference,
                uncertain ? CadRegionRoleConfidence.Uncertain : CadRegionRoleConfidence.Confident,
                $"Reference title '{referenceTitle}' with {geometryLines} geometric entities.",
                uncertain ? $"Reference title '{referenceTitle}' conflicts with floor-plan room/wall geometry." : null,
                null,
                null,
                preferredTitle);
        }

        // 5. No explicit title — infer from layer + geometric evidence.
        if (sectionLayerCount > 0 && sectionLayerCount >= wallLayerCount && !hasStrongPlanGeometry)
        {
            var confident = sectionLayerCount >= 2 && isSparseNonPlan;
            return new RegionRoleClassification(
                CadRegionRole.SectionElevation,
                confident ? CadRegionRoleConfidence.Confident : CadRegionRoleConfidence.Uncertain,
                $"No explicit title; {sectionLayerCount} section/elevation-layer entities without plan wall geometry.",
                confident ? null : "No explicit title; inferred Section / Elevation from layer name.",
                null,
                null,
                null);
        }

        if (detailLayerCount > 0 && !hasStrongPlanGeometry)
        {
            return new RegionRoleClassification(
                CadRegionRole.Detail,
                CadRegionRoleConfidence.Uncertain,
                $"No explicit title; {detailLayerCount} detail-layer entities without wall/room geometry.",
                "No explicit title; inferred Detail from layer name.",
                null,
                null,
                null);
        }

        if (referenceLayerCount > 0 && !hasStrongPlanGeometry)
        {
            return new RegionRoleClassification(
                CadRegionRole.Reference,
                CadRegionRoleConfidence.Uncertain,
                $"No explicit title; {referenceLayerCount} reference-layer entities without wall/room geometry.",
                "No explicit title; inferred Reference from layer name.",
                null,
                null,
                null);
        }

        if (hasStrongPlanGeometry)
        {
            var confident = wallLayerCount >= 4 || parallelWallPairs >= 2;
            return new RegionRoleClassification(
                defaultPlanRole,
                confident ? CadRegionRoleConfidence.Confident : CadRegionRoleConfidence.Uncertain,
                $"No explicit floor title; {wallLayerCount} wall-layer entities, {parallelWallPairs} wall pairs, {roomTextCount} room labels.",
                confident ? null : "No explicit floor-plan title found; confirm whether this region is a floor plan.",
                null,
                null,
                null);
        }

        return new RegionRoleClassification(
            defaultPlanRole,
            CadRegionRoleConfidence.Uncertain,
            $"No explicit title and sparse geometry ({geometryLines} lines, {wallLayerCount} wall-layer entities, {roomTextCount} room labels).",
            "No explicit plan or elevation title and no wall/room geometry detected; edit role if this is an elevation or detail.",
            null,
            null,
            null);
    }

    public static string? FindPreferredTitle(IEnumerable<string> rawTexts)
    {
        var texts = rawTexts.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim()).ToArray();
        var (planTitle, _, _) = ExtractPlanTitle(texts);
        return planTitle
            ?? ExtractMatchingTitle(texts, SectionElevationTokens)
            ?? ExtractMatchingTitle(texts, DetailTokens)
            ?? ExtractMatchingTitle(texts, ReferenceTokens);
    }

    public static string NormalizeForMatch(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return string.Empty;
        var sb = new StringBuilder(input.Length);
        var prevSpace = false;
        foreach (var ch in input.Trim())
        {
            if (ch is '\u0640' || (ch >= '\u064B' && ch <= '\u065F') || ch == '\u0670')
                continue;
            var mapped = ch switch
            {
                'أ' or 'إ' or 'آ' => 'ا',
                'ى' => 'ي',
                _ => char.ToLowerInvariant(ch)
            };
            if (char.IsWhiteSpace(mapped))
            {
                if (!prevSpace)
                {
                    sb.Append(' ');
                    prevSpace = true;
                }
            }
            else
            {
                sb.Append(mapped);
                prevSpace = false;
            }
        }
        return sb.ToString().Trim();
    }

    private static List<string> CollectTexts(IReadOnlyList<CadEntity> entities)
    {
        var texts = new List<string>();
        foreach (var e in entities)
        {
            if (!string.IsNullOrWhiteSpace(e.Text))
                texts.Add(e.Text.Trim());
            if (e.Attributes is not null)
            {
                foreach (var attr in e.Attributes)
                {
                    if (!string.IsNullOrWhiteSpace(attr.Value))
                        texts.Add(attr.Value.Trim());
                }
            }
        }
        return texts;
    }

    private static (string? RawTitle, string? LevelName, FloorRole? FloorRole) ExtractPlanTitle(IReadOnlyList<string> texts)
    {
        foreach (var (token, levelName, role) in ExplicitPlanTitles)
        {
            foreach (var raw in texts)
            {
                var norm = NormalizeForMatch(raw);
                if (norm.Length <= 60 && ContainsPhrase(norm, token))
                {
                    return (raw, levelName, role);
                }
            }
        }

        foreach (var token in GenericPlanTitles)
        {
            foreach (var raw in texts)
            {
                var norm = NormalizeForMatch(raw);
                if (norm.Length <= 40 && ContainsPhrase(norm, token))
                {
                    return (raw, null, null);
                }
            }
        }

        return (null, null, null);
    }

    private static string? ExtractMatchingTitle(IReadOnlyList<string> texts, string[] tokens)
    {
        foreach (var token in tokens)
        {
            foreach (var raw in texts)
            {
                var norm = NormalizeForMatch(raw);
                if (norm.Length <= 60 && ContainsPhrase(norm, token))
                {
                    return raw;
                }
            }
        }
        return null;
    }

    private static bool ContainsAnyToken(string normalized, string[] tokens) =>
        tokens.Any(t => normalized.Contains(t, StringComparison.Ordinal));

    private static bool ContainsPhrase(string normalized, string token)
    {
        var idx = normalized.IndexOf(token, StringComparison.Ordinal);
        if (idx < 0) return false;
        if (token.Length <= 4)
        {
            var leftOk = idx == 0 || !char.IsLetterOrDigit(normalized[idx - 1]);
            var rightIdx = idx + token.Length;
            var rightOk = rightIdx == normalized.Length || !char.IsLetterOrDigit(normalized[rightIdx]);
            return leftOk && rightOk;
        }
        return true;
    }

    private static int CountParallelWallPairs(List<CadEntity> lines)
    {
        if (lines.Count < 2) return 0;
        var segments = new List<(double X1, double Y1, double X2, double Y2, double Ux, double Uy, double Len)>();
        var cap = Math.Min(lines.Count, 120);
        for (var i = 0; i < cap; i++)
        {
            var pts = lines[i].Points;
            if (pts.Count < 2) continue;
            var dx = pts[1].X - pts[0].X;
            var dy = pts[1].Y - pts[0].Y;
            var len = Math.Sqrt(dx * dx + dy * dy);
            if (len < 300) continue;
            segments.Add((pts[0].X, pts[0].Y, pts[1].X, pts[1].Y, dx / len, dy / len, len));
        }

        var pairs = 0;
        for (var i = 0; i < segments.Count; i++)
        {
            var a = segments[i];
            for (var j = i + 1; j < segments.Count; j++)
            {
                var b = segments[j];
                var dot = Math.Abs(a.Ux * b.Ux + a.Uy * b.Uy);
                if (dot < 0.995) continue;

                var vx = b.X1 - a.X1;
                var vy = b.Y1 - a.Y1;
                var perp = Math.Abs(vx * (-a.Uy) + vy * a.Ux);
                if (perp is < 70 or > 500) continue;

                var proj1 = vx * a.Ux + vy * a.Uy;
                var proj2 = (b.X2 - a.X1) * a.Ux + (b.Y2 - a.Y1) * a.Uy;
                var minB = Math.Min(proj1, proj2);
                var maxB = Math.Max(proj1, proj2);
                var overlap = Math.Min(a.Len, maxB) - Math.Max(0.0, minB);
                if (overlap >= 250)
                {
                    pairs++;
                    if (pairs >= 6) return pairs;
                }
            }
        }
        return pairs;
    }
}
