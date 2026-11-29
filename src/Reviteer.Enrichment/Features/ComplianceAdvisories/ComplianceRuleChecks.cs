using System.Globalization;
using Reviteer.Contracts;

namespace Reviteer.Enrichment.Features.ComplianceAdvisories;

internal static class ComplianceRuleChecks
{
    private static readonly string[] BedroomKeywords =
    [
        "bedroom", "master bed", "guest bed", "bed room", "غرفة نوم", "غرفه نوم", "نوم"
    ];

    private static readonly string[] WetRoomKeywords =
    [
        "bath", "wc", "toilet", "restroom", "lavatory", "kitchen", "laundry", "shower",
        "حمام", "دورة مياه", "مطبخ", "غسيل"
    ];

    public static double? EvaluateGroundFloorHeight(
        FirmProfile profile,
        BuildingLevel[] orderedLevels,
        BuildingLevel? groundLevel,
        ComplianceAdvisoryRules rules,
        List<ComplianceAdvisory> advisories)
    {
        double? heightMm = null;
        if (groundLevel is not null)
        {
            var groundIndex = Array.IndexOf(orderedLevels, groundLevel);
            if (groundIndex >= 0 && groundIndex + 1 < orderedLevels.Length)
            {
                heightMm = Math.Round(orderedLevels[groundIndex + 1].ElevationMm - groundLevel.ElevationMm, 2);
            }
        }

        heightMm ??= profile.Defaults.FloorToFloorGroundMm;
        if (heightMm > rules.MaxGroundFloorHeightMm)
        {
            advisories.Add(new ComplianceAdvisory(
                "SBC_MAX_GROUND_FLOOR_HEIGHT",
                rules.CodeReference,
                ComplianceAdvisorySeverity.Advisory,
                "Ground floor height exceeds SBC residential guideline",
                "ارتفاع الدور الأرضي يتجاوز الحد الاسترشادي للكود السعودي",
                string.Create(CultureInfo.InvariantCulture, $"Ground floor height is {heightMm:0.#} mm (advisory max {rules.MaxGroundFloorHeightMm:0.#} mm)."),
                string.Create(CultureInfo.InvariantCulture, $"ارتفاع الدور الأرضي {heightMm:0.#} مم يتجاوز الحد الاسترشادي {rules.MaxGroundFloorHeightMm:0.#} مم."),
                heightMm,
                rules.MaxGroundFloorHeightMm,
                "mm",
                groundLevel is null ? null : [groundLevel.Id]));
        }

        return heightMm;
    }

    public static (double? MinHabitable, double? MinWet) EvaluateCeilings(
        FirmProfile profile,
        SemanticBuildingModel model,
        ComplianceAdvisoryRules rules,
        List<ComplianceAdvisory> advisories)
    {
        if (model.Ceilings.Count == 0)
        {
            var habDefault = profile.Defaults.CeilingHeightHabitableMm;
            var wetDefault = profile.Defaults.CeilingHeightWetAreasMm;
            CheckCeilingValue(habDefault, rules.MinHabitableCeilingHeightMm, false, null, rules, advisories);
            CheckCeilingValue(wetDefault, rules.MinWetAreaCeilingHeightMm, true, null, rules, advisories);
            return (habDefault, wetDefault);
        }

        var wetSlabsByLevel = model.FloorSlabs
            .Where(s => s.IsWetArea && s.Boundary.Count >= 3)
            .GroupBy(s => s.LevelId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.Ordinal);

        var wetRoomsByLevel = model.Rooms
            .Where(r => r.Boundary.Count >= 3 && IsWetRoomName(r.Name))
            .GroupBy(r => r.LevelId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.Ordinal);

        double? minHabitable = null;
        double? minWet = null;
        var badHabitableIds = new List<string>();
        var badWetIds = new List<string>();

        foreach (var ceiling in model.Ceilings)
        {
            if (IsWetCeiling(ceiling, wetSlabsByLevel, wetRoomsByLevel))
            {
                minWet = minWet is null ? ceiling.HeightMm : Math.Min(minWet.Value, ceiling.HeightMm);
                if (ceiling.HeightMm < rules.MinWetAreaCeilingHeightMm) badWetIds.Add(ceiling.Id);
            }
            else
            {
                minHabitable = minHabitable is null ? ceiling.HeightMm : Math.Min(minHabitable.Value, ceiling.HeightMm);
                if (ceiling.HeightMm < rules.MinHabitableCeilingHeightMm) badHabitableIds.Add(ceiling.Id);
            }
        }

        if (badHabitableIds.Count > 0 && minHabitable is { } minHabVal)
            CheckCeilingValue(minHabVal, rules.MinHabitableCeilingHeightMm, false, badHabitableIds, rules, advisories);
        if (badWetIds.Count > 0 && minWet is { } minWetVal)
            CheckCeilingValue(minWetVal, rules.MinWetAreaCeilingHeightMm, true, badWetIds, rules, advisories);

        return (minHabitable, minWet);
    }

    public static double? EvaluateBedrooms(
        SemanticBuildingModel model,
        ComplianceAdvisoryRules rules,
        List<ComplianceAdvisory> advisories)
    {
        double? minArea = null;
        var failingIds = new List<string>();

        foreach (var room in model.Rooms)
        {
            if (room.Boundary.Count < 3 || !IsBedroomName(room.Name)) continue;
            var areaM2 = Math.Round(ComplianceGeometry.PolygonAreaM2(room.Boundary), 2);
            minArea = minArea is null ? areaM2 : Math.Min(minArea.Value, areaM2);
            if (areaM2 < rules.MinBedroomAreaM2) failingIds.Add(room.Id);
        }

        if (failingIds.Count > 0 && minArea is { } measured)
        {
            advisories.Add(new ComplianceAdvisory(
                "SBC_MIN_BEDROOM_AREA",
                rules.CodeReference,
                ComplianceAdvisorySeverity.Advisory,
                "Bedroom floor area below SBC 1101 minimum",
                "مساحة غرفة النوم أقل من الحد الأدنى في الكود السعودي 1101",
                string.Create(CultureInfo.InvariantCulture, $"Minimum detected bedroom area is {measured:0.##} m2 (SBC 1101 minimum {rules.MinBedroomAreaM2:0.##} m2)."),
                string.Create(CultureInfo.InvariantCulture, $"أقل مساحة غرفة نوم مرصودة {measured:0.##} م² والحد الأدنى {rules.MinBedroomAreaM2:0.##} م²."),
                measured,
                rules.MinBedroomAreaM2,
                "m2",
                failingIds));
        }

        return minArea;
    }

    public static double? EvaluateSouthWestWwr(
        SemanticBuildingModel model,
        BuildingLevel? groundLevel,
        ComplianceAdvisoryRules rules,
        List<ComplianceAdvisory> advisories)
    {
        var exteriorWalls = model.Walls.Where(w => w.Role == WallRole.Exterior).ToArray();
        if (exteriorWalls.Length == 0) return null;

        var centroid = ComputeBuildingCentroid(model, groundLevel, exteriorWalls);
        var swWalls = exteriorWalls
            .Where(w => ComplianceGeometry.IsSouthOrWestFacing(w, centroid, model.ProjectInfo.TrueNorthAngleDeg))
            .ToArray();
        if (swWalls.Length == 0) return null;

        var grossAreaMm2 = swWalls.Sum(w => ComplianceGeometry.DistanceMm(w.Start, w.End) * w.HeightMm);
        if (grossAreaMm2 <= 1e-6) return null;

        var swWallIds = swWalls.Select(w => w.Id).ToHashSet(StringComparer.Ordinal);
        var swWindows = model.Openings
            .Where(o => o.Kind == OpeningKind.Window && swWallIds.Contains(o.WallId))
            .ToArray();
        var wwrPercent = Math.Round((swWindows.Sum(w => w.WidthMm * w.HeightMm) / grossAreaMm2) * 100.0, 2);

        if (wwrPercent > rules.MaxSouthWestWwrPercent)
        {
            advisories.Add(new ComplianceAdvisory(
                "NAJDI_MAX_SW_WWR",
                rules.CodeReference,
                ComplianceAdvisorySeverity.Advisory,
                "South/West window-to-wall ratio exceeds Najdi solar advisory",
                "نسبة الفتحات الزجاجية في الواجهات الجنوبية والغربية تتجاوز التوصية النجدية",
                string.Create(CultureInfo.InvariantCulture, $"South/West WWR is {wwrPercent:0.##}% (advisory max {rules.MaxSouthWestWwrPercent:0.##}%)."),
                string.Create(CultureInfo.InvariantCulture, $"نسبة النوافذ إلى الجدار في الواجهات الجنوبية/الغربية {wwrPercent:0.##}% والحد الاسترشادي {rules.MaxSouthWestWwrPercent:0.##}%."),
                wwrPercent,
                rules.MaxSouthWestWwrPercent,
                "%",
                swWindows.Select(w => w.Id).ToArray()));
        }

        return wwrPercent;
    }

    private static void CheckCeilingValue(
        double measuredMm, double thresholdMm, bool isWet, IReadOnlyList<string>? elementIds,
        ComplianceAdvisoryRules rules, List<ComplianceAdvisory> advisories)
    {
        if (measuredMm >= thresholdMm) return;
        advisories.Add(new ComplianceAdvisory(
            isWet ? "SBC_MIN_WET_AREA_CEILING" : "SBC_MIN_HABITABLE_CEILING",
            rules.CodeReference,
            ComplianceAdvisorySeverity.Advisory,
            isWet ? "Wet-area ceiling height below SBC 1101 minimum" : "Habitable room ceiling height below SBC 1101 minimum",
            isWet ? "ارتفاع سقف دورات المياه والمطابخ أقل من الحد الأدنى في الكود السعودي" : "ارتفاع سقف الغرف السكنية أقل من الحد الأدنى في الكود السعودي",
            string.Create(CultureInfo.InvariantCulture, $"Minimum {(isWet ? "wet-area" : "habitable")} ceiling height is {measuredMm:0.#} mm (SBC 1101 minimum {thresholdMm:0.#} mm)."),
            string.Create(CultureInfo.InvariantCulture, $"أقل ارتفاع لسقف {(isWet ? "المناطق الرطبة" : "الغرف السكنية")} {measuredMm:0.#} مم والحد الأدنى {thresholdMm:0.#} مم."),
            measuredMm, thresholdMm, "mm", elementIds));
    }

    private static Point2? ComputeBuildingCentroid(SemanticBuildingModel model, BuildingLevel? groundLevel, WallElement[] exteriorWalls)
    {
        var slabs = groundLevel is null ? model.FloorSlabs : model.FloorSlabs.Where(s => s.LevelId == groundLevel.Id).ToArray();
        var slabPoints = slabs.SelectMany(s => s.Boundary).ToArray();
        if (slabPoints.Length >= 3) return ComplianceGeometry.Centroid(slabPoints);
        var wallPoints = exteriorWalls.SelectMany(w => new[] { w.Start, w.End }).ToArray();
        return wallPoints.Length > 0 ? ComplianceGeometry.Centroid(wallPoints) : null;
    }

    private static bool IsWetCeiling(CeilingElement ceiling, Dictionary<string, FloorSlab[]> wetSlabsByLevel, Dictionary<string, RoomElement[]> wetRoomsByLevel)
    {
        if (ceiling.Boundary.Count == 0) return false;
        var centroid = ComplianceGeometry.Centroid(ceiling.Boundary);
        return (wetSlabsByLevel.TryGetValue(ceiling.LevelId, out var slabs) && slabs.Any(s => ComplianceGeometry.PointInPolygon(centroid, s.Boundary)))
            || (wetRoomsByLevel.TryGetValue(ceiling.LevelId, out var rooms) && rooms.Any(r => ComplianceGeometry.PointInPolygon(centroid, r.Boundary)));
    }

    private static bool IsBedroomName(string name) =>
        BedroomKeywords.Any(k => name.Contains(k, StringComparison.OrdinalIgnoreCase)) && !IsWetRoomName(name);

    private static bool IsWetRoomName(string name) =>
        WetRoomKeywords.Any(k => name.Contains(k, StringComparison.OrdinalIgnoreCase));
}
