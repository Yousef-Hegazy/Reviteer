using System.Globalization;
using Reviteer.Contracts;

namespace Reviteer.Enrichment.Features.ComplianceAdvisories;

internal static class ComplianceSiteAndEnvelopeChecks
{
    public static (double? FrontSetbackMm, double? SideRearSetbackMm, double? GroundCoveragePercent) EvaluateSetbacksAndCoverage(
        ComplianceEvaluationRequest request,
        SemanticBuildingModel model,
        BuildingLevel? groundLevel,
        ComplianceAdvisoryRules rules,
        List<ComplianceAdvisory> advisories)
    {
        var sitePolygon = request.SiteBoundary is { Count: >= 3 }
            ? request.SiteBoundary
            : ComplianceGeometry.TryExtractClosedBoundaryLoop(model.Walls.Where(w => w.Role == WallRole.Boundary).ToArray());

        if (sitePolygon is null)
        {
            if (request.IncludeMissingSiteContextAdvisory)
            {
                advisories.Add(new ComplianceAdvisory(
                    "SBC_SITE_BOUNDARY_NOT_PROVIDED",
                    rules.CodeReference,
                    ComplianceAdvisorySeverity.Info,
                    "Plot boundary not found; setback and coverage checks skipped",
                    "حدود الأرض غير متوفرة؛ تم تخطي فحص الارتدادات ونسبة البناء",
                    "Add closed boundary walls or a site boundary polygon to evaluate SBC 1101 setbacks and ground coverage.",
                    "أضف أسوار الحدود المغلقة أو مضلع قطعة الأرض لتقييم الارتدادات ونسبة تغطية البناء."));
            }
            return (null, null, null);
        }

        var groundFootprints = GetGroundFootprints(model, groundLevel);
        if (groundFootprints.Length == 0) return (null, null, null);

        var siteAreaM2 = ComplianceGeometry.PolygonAreaM2(sitePolygon);
        double? coveragePercent = null;
        if (siteAreaM2 > 1e-6)
        {
            coveragePercent = Math.Round((groundFootprints.Sum(ComplianceGeometry.PolygonAreaM2) / siteAreaM2) * 100.0, 2);
            if (coveragePercent > rules.MaxGroundCoveragePercent)
            {
                advisories.Add(new ComplianceAdvisory(
                    "SBC_MAX_GROUND_COVERAGE",
                    rules.CodeReference,
                    ComplianceAdvisorySeverity.Advisory,
                    "Ground floor plot coverage exceeds SBC 1101 advisory",
                    "نسبة تغطية البناء بالدور الأرضي تتجاوز الحد الاسترشادي",
                    string.Create(CultureInfo.InvariantCulture, $"Ground coverage is {coveragePercent:0.##}% (advisory max {rules.MaxGroundCoveragePercent:0.##}%)."),
                    string.Create(CultureInfo.InvariantCulture, $"نسبة تغطية البناء {coveragePercent:0.##}% تتجاوز الحد الاسترشادي {rules.MaxGroundCoveragePercent:0.##}%."),
                    coveragePercent,
                    rules.MaxGroundCoveragePercent,
                    "%"));
            }
        }

        var siteCentroid = ComplianceGeometry.Centroid(sitePolygon);
        double? minFront = null;
        double? minSideRear = null;
        for (var i = 0; i < sitePolygon.Count; i++)
        {
            var edgeStart = sitePolygon[i];
            var edgeEnd = sitePolygon[(i + 1) % sitePolygon.Count];
            var edgeDist = ComputeMinDistanceToFootprints(edgeStart, edgeEnd, groundFootprints);
            if (ComplianceGeometry.IsFrontEdge(edgeStart, edgeEnd, siteCentroid, request.FrontStreetOrientation))
                minFront = minFront is null ? edgeDist : Math.Min(minFront.Value, edgeDist);
            else
                minSideRear = minSideRear is null ? edgeDist : Math.Min(minSideRear.Value, edgeDist);
        }

        minFront = minFront is null ? null : Math.Round(minFront.Value, 1);
        minSideRear = minSideRear is null ? null : Math.Round(minSideRear.Value, 1);

        if (minFront is { } frontVal && frontVal < rules.FrontSetbackMinMm)
        {
            advisories.Add(new ComplianceAdvisory(
                "SBC_MIN_FRONT_SETBACK",
                rules.CodeReference,
                ComplianceAdvisorySeverity.Advisory,
                "Front setback below SBC 1101 minimum",
                "الارتداد الأمامي أقل من الحد الأدنى في الكود السعودي 1101",
                string.Create(CultureInfo.InvariantCulture, $"Minimum front setback is {frontVal:0.#} mm (advisory min {rules.FrontSetbackMinMm:0.#} mm)."),
                string.Create(CultureInfo.InvariantCulture, $"الارتداد الأمامي {frontVal:0.#} مم أقل من الحد الأدنى {rules.FrontSetbackMinMm:0.#} مم."),
                frontVal,
                rules.FrontSetbackMinMm,
                "mm"));
        }

        if (minSideRear is { } sideVal && sideVal < rules.SideRearSetbackMinMm)
        {
            advisories.Add(new ComplianceAdvisory(
                "SBC_MIN_SIDE_REAR_SETBACK",
                rules.CodeReference,
                ComplianceAdvisorySeverity.Advisory,
                "Side/rear setback below SBC 1101 minimum",
                "الارتداد الجانبي أو الخلفي أقل من الحد الأدنى في الكود السعودي 1101",
                string.Create(CultureInfo.InvariantCulture, $"Minimum side/rear setback is {sideVal:0.#} mm (advisory min {rules.SideRearSetbackMinMm:0.#} mm)."),
                string.Create(CultureInfo.InvariantCulture, $"الارتداد الجانبي/الخلفي {sideVal:0.#} مم أقل من الحد الأدنى {rules.SideRearSetbackMinMm:0.#} مم."),
                sideVal,
                rules.SideRearSetbackMinMm,
                "mm"));
        }

        return (minFront, minSideRear, coveragePercent);
    }

    public static void EvaluateExteriorWallInsulation(
        FirmProfile profile,
        SemanticBuildingModel model,
        ComplianceAdvisoryRules rules,
        List<ComplianceAdvisory> advisories)
    {
        var exteriorWalls = model.Walls.Where(w => w.Role == WallRole.Exterior).ToArray();
        if (exteriorWalls.Length == 0) return;

        var exteriorCatalog = profile.WallThicknessCatalog?.Where(c => c.IsExterior).ToArray() ?? [];
        var thinWalls = exteriorWalls.Where(w =>
            w.ThicknessMm < rules.MinExteriorWallThicknessMm
            || (exteriorCatalog.Length > 0 && !exteriorCatalog.Any(c => w.ThicknessMm >= c.MinMm && w.ThicknessMm <= c.MaxMm))).ToArray();

        if (thinWalls.Length > 0)
        {
            var minThickness = Math.Round(thinWalls.Min(w => w.ThicknessMm), 1);
            advisories.Add(new ComplianceAdvisory(
                "NAJDI_EXTERIOR_WALL_INSULATION",
                rules.CodeReference,
                ComplianceAdvisorySeverity.Advisory,
                "Exterior wall thickness below KSA insulated envelope standard",
                "سماكة الجدار الخارجي أقل من معيار العزل الحراري السعودي",
                string.Create(CultureInfo.InvariantCulture, $"{thinWalls.Length} exterior wall(s) have thickness down to {minThickness:0.#} mm (recommended insulated min {rules.MinExteriorWallThicknessMm:0.#} mm)."),
                string.Create(CultureInfo.InvariantCulture, $"يوجد {thinWalls.Length} جدار خارجي بسماكة تصل إلى {minThickness:0.#} مم أقل من حد العزل الحراري {rules.MinExteriorWallThicknessMm:0.#} مم."),
                minThickness,
                rules.MinExteriorWallThicknessMm,
                "mm",
                thinWalls.Select(w => w.Id).ToArray()));
        }
    }

    public static void EvaluateNajdiParapets(
        FirmProfile profile,
        SemanticBuildingModel model,
        ComplianceAdvisoryRules rules,
        List<ComplianceAdvisory> advisories)
    {
        var requiresStepped = rules.RequiresSteppedNajdiParapet
            || profile.RegionalStyle?.StyleTier is NajdiStyleTier.Traditional or NajdiStyleTier.Transitional;

        var parapets = model.Walls.Where(w => w.Role == WallRole.Parapet).ToArray();
        if (parapets.Length == 0)
        {
            if (requiresStepped && model.Roofs.Count > 0)
            {
                advisories.Add(new ComplianceAdvisory(
                    "NAJDI_MISSING_PARAPET",
                    rules.CodeReference,
                    ComplianceAdvisorySeverity.Advisory,
                    "Roof lacks Najdi parapet walls",
                    "السطح لا يحتوي على سترة نجدية",
                    "Roofs in Central Najdi profiles should include stepped parapet walls per Saudi Architecture Characters guidelines.",
                    "يفضل إضافة سترة نجدية متدرجة على الأسطح وفق موجهات العمارة السعودية."));
            }
            return;
        }

        var outOfRange = parapets.Where(p => p.HeightMm < rules.MinParapetHeightMm || p.HeightMm > rules.MaxParapetHeightMm).ToArray();
        if (outOfRange.Length > 0)
        {
            var minObserved = Math.Round(outOfRange.Min(p => p.HeightMm), 1);
            advisories.Add(new ComplianceAdvisory(
                "NAJDI_PARAPET_HEIGHT",
                rules.CodeReference,
                ComplianceAdvisorySeverity.Advisory,
                "Parapet height outside Najdi / SBC safety range",
                "ارتفاع السترة خارج النطاق المعتمد للعمارة النجدية والكود السعودي",
                string.Create(CultureInfo.InvariantCulture, $"{outOfRange.Length} parapet segment(s) lie outside {rules.MinParapetHeightMm:0.#}–{rules.MaxParapetHeightMm:0.#} mm."),
                string.Create(CultureInfo.InvariantCulture, $"يوجد {outOfRange.Length} أجزاء سترة بارتفاع خارج النطاق {rules.MinParapetHeightMm:0.#}–{rules.MaxParapetHeightMm:0.#} مم."),
                minObserved,
                rules.MinParapetHeightMm,
                "mm",
                outOfRange.Select(p => p.Id).ToArray()));
        }

        if (requiresStepped)
        {
            var flatLevels = parapets
                .GroupBy(p => p.LevelId, StringComparer.Ordinal)
                .Where(g => g.Count() >= 3 && g.Select(p => Math.Round(p.HeightMm, 1)).Distinct().Count() == 1)
                .SelectMany(g => g.Select(p => p.Id))
                .ToArray();
            if (flatLevels.Length > 0)
            {
                advisories.Add(new ComplianceAdvisory(
                    "NAJDI_STEPPED_PARAPET_REQUIRED",
                    rules.CodeReference,
                    ComplianceAdvisorySeverity.Advisory,
                    "Uniform parapet height detected; Najdi tier expects stepped parapets",
                    "السترة ذات ارتفاع موحد؛ الطراز النجدي يتطلب تدرجاً في السترة",
                    "Traditional and Transitional Najdi profiles recommend stepped parapet heights rather than a uniform flat parapet.",
                    "يوصي الطراز النجدي التقليدي والانتقالي باستخدام سترة متدرجة الارتفاع بدلاً من السترة المستوية.",
                    ElementIds: flatLevels));
            }
        }
    }

    private static IReadOnlyList<Point2>[] GetGroundFootprints(SemanticBuildingModel model, BuildingLevel? groundLevel)
    {
        var groundSlabs = model.FloorSlabs
            .Where(s => (groundLevel is null || s.LevelId == groundLevel.Id) && s.Boundary.Count >= 3)
            .Select(s => (Slab: s, Area: ComplianceGeometry.PolygonAreaM2(s.Boundary), Centroid: ComplianceGeometry.Centroid(s.Boundary)))
            .OrderByDescending(x => x.Area)
            .ToArray();
        if (groundSlabs.Length > 0)
        {
            var outer = new List<IReadOnlyList<Point2>>();
            foreach (var item in groundSlabs)
            {
                // Avoid double-counting depressed wet-area slabs nested inside a main structural slab.
                var nested = item.Slab.IsWetArea
                    && outer.Any(parent => ComplianceGeometry.PointInPolygon(item.Centroid, parent));
                if (!nested) outer.Add(item.Slab.Boundary);
            }
            return outer.ToArray();
        }

        var exteriorWalls = model.Walls
            .Where(w => w.Role == WallRole.Exterior && (groundLevel is null || w.LevelId == groundLevel.Id))
            .ToArray();
        var closed = ComplianceGeometry.TryExtractClosedBoundaryLoop(exteriorWalls);
        return closed is null ? [] : [closed];
    }

    private static double ComputeMinDistanceToFootprints(Point2 edgeStart, Point2 edgeEnd, IReadOnlyList<Point2>[] footprints)
    {
        var minDist = double.MaxValue;
        foreach (var ring in footprints)
        {
            for (var i = 0; i < ring.Count; i++)
            {
                var d = ComplianceGeometry.SegmentToSegmentDistanceMm(edgeStart, edgeEnd, ring[i], ring[(i + 1) % ring.Count]);
                if (d < minDist) minDist = d;
            }
        }
        return minDist;
    }
}
