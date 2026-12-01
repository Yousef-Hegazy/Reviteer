using Reviteer.Contracts;
using Reviteer.Enrichment.Features.HeightCascade;
using Reviteer.GeometryEngine.Features.MultiStoryStacking;

namespace Reviteer.Desktop.Features.ConversionPipeline;

internal sealed record ExtractedDatumEvidence(
    double ElevationMm,
    string RawText,
    string SourceLabel,
    FloorRole? HintRole);

internal sealed record ResolvedPlanSlice(
    string LevelId,
    string LevelName,
    double? ElevationMm,
    FloorRole FloorRole,
    Point2? BasePoint,
    double RotationDeg,
    string FilePath,
    string FileName,
    string? RegionId,
    HeightSourceTier DatumSource,
    string DatumEvidence,
    bool UsesProfileDefault,
    RawCadGraph Graph);

internal sealed record MultiStoryPlanResolution(
    IReadOnlyList<ResolvedPlanSlice> PlanSlices,
    IReadOnlyList<CadRegionSummary> Regions,
    IReadOnlyList<LevelStackPreviewItem> LevelAssignments,
    IReadOnlyList<ExtractedDatumEvidence> DatumEvidence,
    IReadOnlySet<string> ActivePlanEntityIds);

internal static class MultiStoryPlanResolver
{
    public static MultiStoryPlanResolution Resolve(
        IReadOnlyList<RawCadGraph> graphs,
        CadCoordinationDecision? coordination,
        IReadOnlyList<CadFileCoordinationOverride>? overrides,
        FirmProfileDefaults defaults)
    {
        ArgumentNullException.ThrowIfNull(graphs);
        ArgumentNullException.ThrowIfNull(defaults);

        var overrideByPath = (overrides ?? [])
            .Where(o => !string.IsNullOrWhiteSpace(o.Path))
            .GroupBy(o => NormalizePath(o.Path), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Last(), StringComparer.OrdinalIgnoreCase);

        var datumEvidence = new List<ExtractedDatumEvidence>();
        var regionSummaries = new List<CadRegionSummary>();
        var rawSlices = new List<(
            string FilePath,
            string FileName,
            string? RegionId,
            string? ExplicitLevelName,
            double? ExplicitElevationMm,
            FloorRole? InferredRole,
            Point2? BasePoint,
            double RotationDeg,
            RawCadGraph Graph,
            CadSpatialRegion? Region)>();

        for (var i = 0; i < graphs.Count; i++)
        {
            var graph = graphs[i];
            var summary = coordination is not null && i < coordination.Files.Count ? coordination.Files[i] : null;
            var filePath = summary?.Path ?? graph.FileNamespace ?? $"file-{i + 1}";
            var fileName = summary?.FileName ?? Path.GetFileName(filePath);
            overrideByPath.TryGetValue(NormalizePath(filePath), out var fileOverride);

            var fileRole = fileOverride?.Role ?? summary?.Role
                ?? (i > 0 && IsDatumOnlyGraph(graph) ? CadFileRole.Elevation : CadFileRole.PrimaryPlan);
            var rotationDeg = fileOverride?.RotationDeg ?? summary?.Transform.RotationDeg ?? 0.0;

            if (fileRole is CadFileRole.Elevation or CadFileRole.Section)
            {
                ExtractDatumEvidenceFromEntities(graph.Entities, fileName, datumEvidence);
                continue;
            }

            if (fileRole is CadFileRole.Detail or CadFileRole.Reference or CadFileRole.SiteSurvey)
            {
                continue;
            }

            var regions = CadSpatialRegions.Detect(graph);
            if (regions.Count > 1)
            {
                var regionOverrides = (fileOverride?.Regions ?? [])
                    .GroupBy(r => r.RegionId, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.Last(), StringComparer.OrdinalIgnoreCase);

                var resolvedRoles = regions
                    .Select(r => regionOverrides.TryGetValue(r.Id, out var ro) && ro.Role is not null
                        ? ro.Role.Value
                        : InferRegionRole(r, fileRole, regions.Count))
                    .ToArray();

                for (var rIdx = 0; rIdx < regions.Count; rIdx++)
                {
                    var region = regions[rIdx];
                    var regionRole = resolvedRoles[rIdx];
                    regionOverrides.TryGetValue(region.Id, out var ro);

                    var entityIdSet = region.ElementIds.ToHashSet(StringComparer.Ordinal);
                    var regionEntities = graph.Entities.Where(e => entityIdSet.Contains(e.Id)).ToArray();

                    if (regionRole == CadRegionRole.SectionElevation)
                    {
                        ExtractDatumEvidenceFromEntities(regionEntities, $"{fileName} ({region.Id})", datumEvidence);
                        regionSummaries.Add(new CadRegionSummary(
                            region.Id,
                            filePath,
                            fileName,
                            regionRole,
                            region.SampleText,
                            region.ElementCount,
                            new Point2(region.BoundsMm.MinX, region.BoundsMm.MinY),
                            new Point2(region.BoundsMm.MaxX, region.BoundsMm.MaxY),
                            DatumSource: "Section/Elevation evidence"));
                        continue;
                    }

                    if (regionRole is CadRegionRole.Detail or CadRegionRole.Reference)
                    {
                        regionSummaries.Add(new CadRegionSummary(
                            region.Id,
                            filePath,
                            fileName,
                            regionRole,
                            region.SampleText,
                            region.ElementCount,
                            new Point2(region.BoundsMm.MinX, region.BoundsMm.MinY),
                            new Point2(region.BoundsMm.MaxX, region.BoundsMm.MaxY)));
                        continue;
                    }

                    var regionGraph = graph with { Entities = regionEntities };
                    var basePoint = new Point2(
                        (region.BoundsMm.MinX + region.BoundsMm.MaxX) / 2.0,
                        (region.BoundsMm.MinY + region.BoundsMm.MaxY) / 2.0);
                    var levelName = ro?.LevelName;
                    var roleHint = InferFloorRole(!string.IsNullOrWhiteSpace(levelName) ? levelName : region.SampleText, ro?.ElevationMm);

                    rawSlices.Add((
                        filePath,
                        fileName,
                        region.Id,
                        levelName,
                        ro?.ElevationMm,
                        roleHint,
                        basePoint,
                        rotationDeg,
                        regionGraph,
                        region));

                    regionSummaries.Add(new CadRegionSummary(
                        region.Id,
                        filePath,
                        fileName,
                        regionRole,
                        region.SampleText,
                        region.ElementCount,
                        new Point2(region.BoundsMm.MinX, region.BoundsMm.MinY),
                        new Point2(region.BoundsMm.MaxX, region.BoundsMm.MaxY),
                        AssignedLevelName: levelName,
                        AssignedElevationMm: ro?.ElevationMm));
                }
            }
            else
            {
                var explicitElev = fileOverride?.ElevationMm
                    ?? (summary is not null && Math.Abs(summary.ElevationMm) > 1e-6 ? summary.ElevationMm : null);
                var levelName = fileOverride?.LevelName ?? summary?.LevelName;
                FloorRole? roleHint = InferFloorRole(!string.IsNullOrWhiteSpace(levelName) ? levelName : (GetSampleText(graph) ?? fileName), explicitElev);

                rawSlices.Add((
                    filePath,
                    fileName,
                    null,
                    levelName,
                    explicitElev,
                    roleHint,
                    ComputeGraphCenter(graph),
                    rotationDeg,
                    graph,
                    null));
            }
        }

        // Order datum evidence deterministically by elevation ascending.
        var sortedDatums = datumEvidence
            .GroupBy(d => Math.Round(d.ElevationMm, 1))
            .Select(g => g.First())
            .OrderBy(d => d.ElevationMm)
            .ToArray();

        // Assign level IDs, elevations, and datum sources in stacking order.
        var orderedIndices = Enumerable.Range(0, rawSlices.Count)
            .OrderBy(idx => RoleRank(rawSlices[idx].InferredRole ?? FloorRole.Typical))
            .ThenBy(idx => rawSlices[idx].ExplicitElevationMm ?? double.MaxValue)
            .ThenBy(idx => idx)
            .ToArray();

        var resolvedSlices = new ResolvedPlanSlice[rawSlices.Count];
        var levelPreviews = new LevelStackPreviewItem[rawSlices.Count];

        var groundPos = Array.FindIndex(orderedIndices, idx => (rawSlices[idx].InferredRole ?? FloorRole.Typical) == FloorRole.Ground);
        if (groundPos < 0) groundPos = Array.FindIndex(orderedIndices, idx => (rawSlices[idx].InferredRole ?? FloorRole.Typical) != FloorRole.Basement);
        if (groundPos < 0 && orderedIndices.Length > 0) groundPos = 0;

        var usedDatumIndices = new HashSet<int>();
        var elevations = new double[rawSlices.Count];
        var datumSources = new HeightSourceTier[rawSlices.Count];
        var datumReasons = new string[rawSlices.Count];
        var usesDefaults = new bool[rawSlices.Count];

        if (orderedIndices.Length > 0)
        {
            var groundIdx = orderedIndices[groundPos];
            AssignGroundElevation(groundIdx);

            for (var pos = groundPos - 1; pos >= 0; pos--)
            {
                var idx = orderedIndices[pos];
                var prevElev = elevations[orderedIndices[pos + 1]];
                AssignStackedElevation(idx, prevElev - defaults.FloorToFloorTypicalMm, defaults.FloorToFloorTypicalMm);
            }

            for (var pos = groundPos + 1; pos < orderedIndices.Length; pos++)
            {
                var idx = orderedIndices[pos];
                var prevIdx = orderedIndices[pos - 1];
                var prevRole = rawSlices[prevIdx].InferredRole ?? FloorRole.Typical;
                var step = prevRole == FloorRole.Ground ? defaults.FloorToFloorGroundMm : defaults.FloorToFloorTypicalMm;
                AssignStackedElevation(idx, elevations[prevIdx] + step, step);
            }
        }

        void AssignGroundElevation(int idx)
        {
            var slice = rawSlices[idx];
            if (slice.ExplicitElevationMm is { } explicitElev)
            {
                elevations[idx] = Math.Round(explicitElev, 3);
                datumSources[idx] = HeightSourceTier.Extracted;
                datumReasons[idx] = $"Explicit override ({elevations[idx]:0.##} mm)";
                usesDefaults[idx] = false;
                return;
            }

            var datumMatch = FindBestDatum(slice.InferredRole ?? FloorRole.Ground, sortedDatums, usedDatumIndices, preferZeroOrLowestNonNegative: true);
            if (datumMatch is { } match)
            {
                usedDatumIndices.Add(match.Index);
                elevations[idx] = Math.Round(match.Datum.ElevationMm, 3);
                datumSources[idx] = HeightSourceTier.Extracted;
                datumReasons[idx] = $"{match.Datum.SourceLabel}: {match.Datum.RawText}";
                usesDefaults[idx] = false;
                return;
            }

            elevations[idx] = Math.Round(defaults.GroundFloorElevationAboveStreetMm, 3);
            datumSources[idx] = HeightSourceTier.ProfileDefault;
            datumReasons[idx] = $"Profile default (GroundFloorElevationAboveStreetMm = {defaults.GroundFloorElevationAboveStreetMm:0.##} mm)";
            usesDefaults[idx] = true;
        }

        void AssignStackedElevation(int idx, double defaultElev, double stepMm)
        {
            var slice = rawSlices[idx];
            if (slice.ExplicitElevationMm is { } explicitElev)
            {
                elevations[idx] = Math.Round(explicitElev, 3);
                datumSources[idx] = HeightSourceTier.Extracted;
                datumReasons[idx] = $"Explicit override ({elevations[idx]:0.##} mm)";
                usesDefaults[idx] = false;
                return;
            }

            var datumMatch = FindBestDatum(slice.InferredRole ?? FloorRole.Typical, sortedDatums, usedDatumIndices, preferZeroOrLowestNonNegative: false);
            if (datumMatch is { } match)
            {
                usedDatumIndices.Add(match.Index);
                elevations[idx] = Math.Round(match.Datum.ElevationMm, 3);
                datumSources[idx] = HeightSourceTier.Extracted;
                datumReasons[idx] = $"{match.Datum.SourceLabel}: {match.Datum.RawText}";
                usesDefaults[idx] = false;
                return;
            }

            elevations[idx] = Math.Round(defaultElev, 3);
            datumSources[idx] = HeightSourceTier.ProfileDefault;
            datumReasons[idx] = $"Profile default (+{stepMm:0.##} mm floor-to-floor)";
            usesDefaults[idx] = true;
        }

        for (var pos = 0; pos < orderedIndices.Length; pos++)
        {
            var idx = orderedIndices[pos];
            var slice = rawSlices[idx];
            var levelId = $"level-{pos + 1}";
            var levelName = string.IsNullOrWhiteSpace(slice.ExplicitLevelName)
                ? $"Level {pos + 1}"
                : slice.ExplicitLevelName!;
            var floorRole = slice.InferredRole ?? FloorRole.Typical;
            if (orderedIndices.Length == 1 && floorRole == FloorRole.Typical && (elevations[idx] >= 0 && elevations[idx] < 1000))
                floorRole = FloorRole.Ground;
            double floorHeight;
            if (pos + 1 < orderedIndices.Length)
            {
                var nextElev = elevations[orderedIndices[pos + 1]];
                var delta = nextElev - elevations[idx];
                floorHeight = delta > 0
                    ? Math.Round(delta, 3)
                    : (floorRole == FloorRole.Ground ? defaults.FloorToFloorGroundMm : defaults.FloorToFloorTypicalMm);
            }
            else
            {
                floorHeight = floorRole == FloorRole.Ground ? defaults.FloorToFloorGroundMm : defaults.FloorToFloorTypicalMm;
            }

            resolvedSlices[idx] = new ResolvedPlanSlice(
                levelId,
                levelName,
                elevations[idx],
                floorRole,
                slice.BasePoint,
                slice.RotationDeg,
                slice.FilePath,
                slice.FileName,
                slice.RegionId,
                datumSources[idx],
                datumReasons[idx],
                usesDefaults[idx],
                slice.Graph);

            levelPreviews[pos] = new LevelStackPreviewItem(
                levelId,
                levelName,
                elevations[idx],
                floorHeight,
                floorRole.ToString(),
                slice.FileName,
                slice.RegionId,
                datumSources[idx],
                datumReasons[idx],
                slice.RegionId is not null ? "RegionBounds" : "SharedOrigin",
                usesDefaults[idx]);
        }

        // Update region summaries with resolved elevation & datum source.
        for (var i = 0; i < regionSummaries.Count; i++)
        {
            var rs = regionSummaries[i];
            var matched = resolvedSlices.FirstOrDefault(s =>
                s is not null &&
                string.Equals(s.RegionId, rs.RegionId, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(NormalizePath(s.FilePath), NormalizePath(rs.FilePath), StringComparison.OrdinalIgnoreCase));
            if (matched is not null)
            {
                regionSummaries[i] = rs with
                {
                    AssignedLevelName = matched.LevelName,
                    AssignedElevationMm = matched.ElevationMm,
                    DatumSource = matched.DatumEvidence
                };
            }
        }

        var activeIds = resolvedSlices
            .Where(s => s is not null)
            .SelectMany(s => s.Graph.Entities.Select(e => e.Id))
            .ToHashSet(StringComparer.Ordinal);

        return new MultiStoryPlanResolution(
            resolvedSlices.Where(s => s is not null).ToArray(),
            regionSummaries,
            levelPreviews.Where(l => l is not null).ToArray(),
            sortedDatums,
            activeIds);
    }

    private static (int Index, ExtractedDatumEvidence Datum)? FindBestDatum(
        FloorRole role,
        ExtractedDatumEvidence[] sortedDatums,
        HashSet<int> usedIndices,
        bool preferZeroOrLowestNonNegative)
    {
        if (preferZeroOrLowestNonNegative)
        {
            for (var i = 0; i < sortedDatums.Length; i++)
            {
                if (!usedIndices.Contains(i) && sortedDatums[i].HintRole == FloorRole.Ground)
                    return (i, sortedDatums[i]);
            }

            for (var i = 0; i < sortedDatums.Length; i++)
            {
                if (!usedIndices.Contains(i) && sortedDatums[i].ElevationMm >= -1e-3)
                    return (i, sortedDatums[i]);
            }
        }

        for (var i = 0; i < sortedDatums.Length; i++)
        {
            if (usedIndices.Contains(i)) continue;
            if (sortedDatums[i].HintRole == role) return (i, sortedDatums[i]);
        }

        for (var i = 0; i < sortedDatums.Length; i++)
        {
            if (!usedIndices.Contains(i)) return (i, sortedDatums[i]);
        }

        return null;
    }

    private static void ExtractDatumEvidenceFromEntities(
        IEnumerable<CadEntity> entities,
        string sourceLabel,
        List<ExtractedDatumEvidence> output)
    {
        foreach (var entity in entities)
        {
            var texts = new List<string>();
            if (!string.IsNullOrWhiteSpace(entity.Text)) texts.Add(entity.Text);
            if (entity.Attributes is not null)
            {
                foreach (var attr in entity.Attributes)
                {
                    if (!string.IsNullOrWhiteSpace(attr.Value)) texts.Add(attr.Value);
                }
            }

            foreach (var raw in texts)
            {
                var elev = HeightAnnotationParser.ParseDatumElevationMm(raw) ?? ExtractEmbeddedDatumMm(raw);
                if (elev is null) continue;
                var hint = InferFloorRole(raw, elev);
                output.Add(new ExtractedDatumEvidence(elev.Value, raw.Trim(), sourceLabel, hint));
            }
        }
    }

    private static bool IsDatumOnlyGraph(RawCadGraph graph) =>
        graph.Entities.Count > 0 &&
        graph.Entities.All(e => e.Type is "TEXT" or "MTEXT") &&
        graph.Entities.Any(e => (HeightAnnotationParser.ParseDatumElevationMm(e.Text ?? string.Empty) ?? ExtractEmbeddedDatumMm(e.Text ?? string.Empty)) is not null);

    private static double? ExtractEmbeddedDatumMm(string raw)
    {
        var match = System.Text.RegularExpressions.Regex.Match(
            raw,
            @"(?:^|\s)([+-]\d+(?:\.\d+)?)\s*(?:m)?\s*$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        return match.Success ? HeightAnnotationParser.ParseDatumElevationMm(match.Groups[1].Value) : null;
    }

    internal static CadRegionRole InferRegionRole(CadSpatialRegion region, CadFileRole fileRole, int totalRegions)
    {
        var combined = $"{region.SampleText} {string.Join(' ', region.Layers)}";
        if (ContainsAny(combined, "section", "elevation", "datum", "مقطع", "واجهة"))
            return CadRegionRole.SectionElevation;
        if (ContainsAny(combined, "detail", "blowup", "تفصيل"))
            return CadRegionRole.Detail;
        if (ContainsAny(combined, "titleblock", "legend", "notes", "keyplan", "schedule", "reference", "جدول", "ملاحظات"))
            return CadRegionRole.Reference;
        if (fileRole == CadFileRole.FloorPlan || totalRegions > 1)
            return CadRegionRole.Storey;
        return CadRegionRole.Building;
    }

    private static string InferLevelName(string? sampleText, string? fileName, int index)
    {
        var candidate = !string.IsNullOrWhiteSpace(sampleText) ? sampleText! : (fileName ?? string.Empty);
        if (ContainsAny(candidate, "basement", "cellar", "قبو", "بدروم")) return "Basement";
        if (ContainsAny(candidate, "ground", "gf", "أرضي", "ارضي")) return "Ground Floor";
        if (ContainsAny(candidate, "first", "1st", "ff", "أول", "اول")) return "First Floor";
        if (ContainsAny(candidate, "second", "2nd", "sf", "ثاني")) return "Second Floor";
        if (ContainsAny(candidate, "third", "3rd", "ثالث")) return "Third Floor";
        if (ContainsAny(candidate, "roof", "penthouse", "سطح")) return "Roof";
        if (ContainsAny(candidate, "annex", "ملحق")) return "Annex";
        return $"Level {index + 1}";
    }

    private static FloorRole InferFloorRole(string? text, double? elevationMm)
    {
        var name = text ?? string.Empty;
        if (ContainsAny(name, "roof", "penthouse", "parapet", "سطح")) return FloorRole.Roof;
        if (ContainsAny(name, "annex", "ملحق")) return FloorRole.Annex;
        if (ContainsAny(name, "basement", "cellar", "قبو", "بدروم") || elevationMm is < 0) return FloorRole.Basement;
        if (ContainsAny(name, "ground", "gf", "أرضي", "ارضي") || elevationMm is >= 0 and < 1000) return FloorRole.Ground;
        return FloorRole.Typical;
    }

    private static int RoleRank(FloorRole role) => role switch
    {
        FloorRole.Basement => 0,
        FloorRole.Ground => 1,
        FloorRole.Typical => 2,
        FloorRole.Annex => 3,
        FloorRole.Roof => 4,
        _ => 2
    };

    private static string? GetSampleText(RawCadGraph graph) =>
        graph.Entities
            .Select(e => e.Text?.Trim())
            .FirstOrDefault(t => !string.IsNullOrWhiteSpace(t) && t.Length is >= 2 and <= 40);

    private static Point2? ComputeGraphCenter(RawCadGraph graph)
    {
        var pts = graph.Entities.SelectMany(e => e.Points).ToArray();
        if (pts.Length == 0) return null;
        return new Point2((pts.Min(p => p.X) + pts.Max(p => p.X)) / 2.0, (pts.Min(p => p.Y) + pts.Max(p => p.Y)) / 2.0);
    }

    private static bool ContainsAny(string text, params string[] tokens) =>
        tokens.Any(t => text.Contains(t, StringComparison.OrdinalIgnoreCase));

    private static string NormalizePath(string path) =>
        Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
}
