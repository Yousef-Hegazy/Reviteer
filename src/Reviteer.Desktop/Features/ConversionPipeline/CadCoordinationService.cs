using Reviteer.Contracts;
using Reviteer.Ingestion.Features.AcadSharpImport;
using Reviteer.Ingestion.Features.Normalization;
using Reviteer.Ingestion.Features.XrefResolution;
using Reviteer.Standards.Features.ProfileLoader;

namespace Reviteer.Desktop.Features.ConversionPipeline;

public sealed class CoordinationBlockedException(CadCoordinationDecision decision)
    : InvalidOperationException($"COORDINATION_BLOCKED: {string.Join(" ", decision.BlockingReasons)}")
{
    public CadCoordinationDecision Decision { get; } = decision;
}

public sealed record CoordinatedIngestionOutput(
    IReadOnlyList<RawCadGraph> Graphs,
    CadCoordinationDecision Decision);

public sealed class CadCoordinationService(
    ICadIngestionProvider ingestion,
    TrustedPathGuard paths,
    IFirmProfileLoader? profileLoader = null)
{
    private const double FarOriginThresholdMm = 1_000_000.0;
    private const int MaxIngestionParallelism = 4;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> hostDirectories = new(StringComparer.OrdinalIgnoreCase);

    public async Task<CadCoordinationDecision> InspectAsync(
        InspectCadCoordinationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.ProfilePath))
        {
            throw new InvalidOperationException("PROFILE_REQUIRED: Coordination inspection requires the selected local firm profile.");
        }

        var output = await IngestCoordinatedAsync(
            request.CadPaths,
            request.Overrides,
            request.ArabicCadNormalization,
            request.RequireCoordinateAlignment,
            request.ProfilePath,
            cancellationToken).ConfigureAwait(false);
        return output.Decision;
    }

    public async Task<CoordinatedIngestionOutput> IngestCoordinatedAsync(
        IReadOnlyList<string> cadPaths,
        IReadOnlyList<CadFileCoordinationOverride>? overrides = null,
        bool arabicCadNormalization = true,
        bool requireCoordinateAlignment = false,
        string? profilePath = null,
        CancellationToken cancellationToken = default)
    {
        if (cadPaths is null || cadPaths.Count == 0)
            throw new ArgumentException("At least one CAD file is required.", nameof(cadPaths));

        var profileDefaults = await LoadProfileDefaultsAsync(profilePath, cancellationToken).ConfigureAwait(false);

        var validatedPaths = cadPaths.Select(p => paths.Validate(p, PipelineFileRole.Cad)).ToArray();
        foreach (var validatedPath in validatedPaths)
        {
            if (Path.GetDirectoryName(validatedPath) is { } hostDirectory) hostDirectories.TryAdd(hostDirectory, 0);
        }
        var overridesByPath = BuildOverrideMap(overrides);

        var sharedXrefCache = new CadXrefCache();
        var loadedArray = new LoadedCadFile[validatedPaths.Length];
        var degree = Math.Clamp(Environment.ProcessorCount / 2, 1, MaxIngestionParallelism);
        await Parallel.ForEachAsync(
            Enumerable.Range(0, validatedPaths.Length),
            new ParallelOptions { MaxDegreeOfParallelism = degree, CancellationToken = cancellationToken },
            async (i, token) =>
            {
                loadedArray[i] = await LoadFileAsync(
                    validatedPaths[i], i, overridesByPath, arabicCadNormalization, sharedXrefCache, token).ConfigureAwait(false);
            }).ConfigureAwait(false);

        var loadedFiles = new List<LoadedCadFile>(loadedArray);
        var allXrefDiagnostics = loadedFiles.SelectMany(f => f.XrefResult.Diagnostics).ToList();

        // Compute world bounds across spatial files (excluding pure elevation/section/detail/reference sheets).
        var spatialFiles = loadedFiles
            .Where(f => f.Role is CadFileRole.PrimaryPlan or CadFileRole.Building or CadFileRole.FloorPlan or CadFileRole.SiteSurvey or CadFileRole.Xref)
            .ToArray();
        var anchorFiles = spatialFiles.Length > 0 ? spatialFiles : loadedFiles.ToArray();

        var primaryIndex = FindPrimaryIndex(anchorFiles);
        var primaryFile = anchorFiles[primaryIndex];
        var (worldMin, _) = CadCoordinationBoundsHelper.ComputeCombinedBounds(anchorFiles.Select(f => f.WorldMmGraph));
        var isFarOrigin = worldMin is not null && anchorFiles.Any(f => CadCoordinationBoundsHelper.HasFarWorldCoordinates(f.WorldMmGraph));

        var primaryTx = primaryFile.Override?.TranslationXMm ?? 0.0;
        var primaryTy = primaryFile.Override?.TranslationYMm ?? 0.0;
        var primaryRot = primaryFile.Override?.RotationDeg ?? 0.0;
        var primaryElev = primaryFile.Override?.ElevationMm ?? 0.0;

        // If user entered a far-from-origin (>10km/1km) explicit survey translation on PrimaryPlan,
        // carry it in SharedOriginMm rather than pushing Revit geometry outside the 10-mile limit.
        var explicitFarSurvey = Math.Abs(primaryTx) > FarOriginThresholdMm ||
                                Math.Abs(primaryTy) > FarOriginThresholdMm ||
                                Math.Abs(primaryElev) > FarOriginThresholdMm;
        var hasFarZ = worldMin is not null &&
                      (Math.Abs(worldMin.Z) > FarOriginThresholdMm ||
                       (isFarOrigin && Math.Abs(worldMin.Z) > 50_000.0));
        var sharedOriginZ = hasFarZ && worldMin is not null
            ? Math.Round(worldMin.Z, 3) + primaryElev
            : primaryElev;

        var sharedOrigin = isFarOrigin && worldMin is not null
            ? new Point3(Math.Round(worldMin.X, 3), Math.Round(worldMin.Y, 3), sharedOriginZ)
            : explicitFarSurvey
                ? new Point3(-primaryTx, -primaryTy, sharedOriginZ)
                : new Point3(0, 0, sharedOriginZ);

        var globalBlocking = new List<string>();
        var summaries = new List<CadFileCoordinationSummary>(loadedFiles.Count);
        var finalGraphs = new List<RawCadGraph>(loadedFiles.Count);

        var hasExplicitAlignmentOnPrimary = primaryFile.Override?.TranslationXMm is not null ||
                                            primaryFile.Override?.TranslationYMm is not null ||
                                            primaryFile.Override?.RotationDeg is not null ||
                                            primaryFile.Override?.ElevationMm is not null;

        var referencedByPrimary = primaryFile.XrefResult.Diagnostics
            .Where(d => d.Code == "Resolved" && !string.IsNullOrWhiteSpace(d.ResolvedPath))
            .Select(d => d.ResolvedPath!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < loadedFiles.Count; i++)
        {
            var file = loadedFiles[i];
            var fileBlocking = new List<string>(file.UnitAnalysis.BlockingReasons);
            fileBlocking.AddRange(file.XrefResult.BlockingReasons);

            var isPrimary = ReferenceEquals(file, primaryFile);
            var isNonPlanSheet = file.Role is CadFileRole.Elevation or CadFileRole.Section or CadFileRole.Detail or CadFileRole.Reference;
            var hasExplicitOffset = file.Override?.TranslationXMm is not null ||
                                    file.Override?.TranslationYMm is not null ||
                                    file.Override?.RotationDeg is not null ||
                                    file.Override?.ElevationMm is not null;

            double tx = isPrimary && explicitFarSurvey ? 0.0 : (file.Override?.TranslationXMm ?? (isPrimary ? primaryTx : 0.0));
            double ty = isPrimary && explicitFarSurvey ? 0.0 : (file.Override?.TranslationYMm ?? (isPrimary ? primaryTy : 0.0));
            double tz = isPrimary ? 0.0 : (file.Override?.ElevationMm ?? 0.0);
            double rot = file.Override?.RotationDeg ?? (isPrimary ? primaryRot : 0.0);

            CadAlignmentStatus alignStatus;
            string alignMethod;

            if (isNonPlanSheet)
            {
                alignStatus = CadAlignmentStatus.Resolved;
                alignMethod = "DatumSheet";
            }
            else if (isPrimary)
            {
                alignStatus = isFarOrigin
                    ? CadAlignmentStatus.Rebased
                    : CadAlignmentStatus.Resolved;
                alignMethod = isFarOrigin
                    ? (hasExplicitAlignmentOnPrimary ? "SurveyRebase+ExplicitTransform" : "SurveyRebase")
                    : (hasExplicitAlignmentOnPrimary ? "ExplicitTransform" : "Identity");
            }
            else if (referencedByPrimary.Contains(file.Path))
            {
                alignStatus = CadAlignmentStatus.Resolved;
                alignMethod = "XrefInsert";
            }
            else if (hasExplicitOffset)
            {
                alignStatus = isFarOrigin ? CadAlignmentStatus.Rebased : CadAlignmentStatus.Resolved;
                alignMethod = "ExplicitTransform";
            }
            else if (CadCoordinationBoundsHelper.TryShareCoordinateOverlap(primaryFile.WorldMmGraph, file.WorldMmGraph) &&
                     !requireCoordinateAlignment)
            {
                alignStatus = isFarOrigin ? CadAlignmentStatus.Rebased : CadAlignmentStatus.Resolved;
                alignMethod = "SharedWorldOrigin";
            }
            else
            {
                alignStatus = CadAlignmentStatus.Unresolved;
                alignMethod = "Unresolved";
                fileBlocking.Add(
                    $"Unresolved alignment for '{file.FileName}' ({file.Role}): specify translation/rotation/elevation, attach as relative XREF, or verify alignment before coordinate-dependent export.");
            }

            if (fileBlocking.Count > 0 && alignStatus is CadAlignmentStatus.Unresolved)
            {
                alignStatus = CadAlignmentStatus.Blocked;
            }

            var originToSubtract = isNonPlanSheet ? new Point3(0, 0, 0) : sharedOrigin;
            var effectiveRebased = (isFarOrigin || explicitFarSurvey) && !isNonPlanSheet;
            var finalTransform = new CadTransformSpec(
                MillimetersPerUnit: file.UnitAnalysis.EffectiveMillimetersPerUnit,
                SourceOriginMm: originToSubtract,
                TargetOffsetMm: new Point3(tx, ty, tz),
                RotationDeg: rot,
                IsRebased: effectiveRebased,
                SourceInsUnits: file.UnitAnalysis.InsUnits,
                UnitEvidence: file.UnitAnalysis.Evidence);

            // WorldMmGraph already had scale applied, so apply origin rebase + target offset + rotation from mm.
            var zeroOriginRebase = finalTransform with { MillimetersPerUnit = 1.0 };
            var transformedEntities = file.WorldMmGraph.Entities
                .Select(e => CadCoordinateTransform.TransformEntityFromMm(e, zeroOriginRebase))
                .ToArray();

            var transformedGraph = file.WorldMmGraph with
            {
                Units = "mm",
                Origin = originToSubtract,
                Transform = finalTransform,
                Entities = transformedEntities
            };

            finalGraphs.Add(transformedGraph);
            globalBlocking.AddRange(fileBlocking);

            summaries.Add(new CadFileCoordinationSummary(
                FileId: file.FileId,
                FileName: file.FileName,
                Path: file.Path,
                Role: file.Role,
                DetectedInsUnits: file.UnitAnalysis.InsUnits,
                DetectedUnitLabel: file.UnitAnalysis.DetectedUnitLabel,
                UnitStatus: file.UnitAnalysis.Status,
                SuggestedMillimetersPerUnit: file.UnitAnalysis.SuggestedMillimetersPerUnit,
                EffectiveMillimetersPerUnit: file.UnitAnalysis.EffectiveMillimetersPerUnit,
                UnitEvidence: file.UnitAnalysis.Evidence,
                SampleWidthsInDrawingUnits: file.UnitAnalysis.CandidateWidths,
                ExtentMinDrawingUnits: file.UnitAnalysis.ExtentMin,
                ExtentMaxDrawingUnits: file.UnitAnalysis.ExtentMax,
                AlignmentStatus: alignStatus,
                AlignmentMethod: alignMethod,
                Transform: finalTransform,
                KnownDistanceCheck: file.UnitAnalysis.KnownDistanceCheck,
                XrefCount: file.XrefResult.TotalXrefCount,
                ResolvedXrefCount: file.XrefResult.ResolvedXrefCount,
                BlockingReasons: fileBlocking.Distinct(StringComparer.Ordinal).ToArray(),
                LevelName: file.Override?.LevelName,
                ElevationMm: tz));
        }

        // Shared coordinates of Revit Internal Origin (0,0,0) in survey mm:
        var primaryFinalTransform = summaries[loadedFiles.IndexOf(primaryFile)].Transform;
        var internalOriginSurveyMm = CadCoordinateTransform.InvertFromMm(primaryFinalTransform, new Point3(0, 0, 0));
        var trueNorthAngleDeg = CadCoordinateTransform.NormalizeAngleDeg(-primaryFinalTransform.RotationDeg);

        var distinctBlocking = globalBlocking.Distinct(StringComparer.Ordinal).ToArray();
        var overallAlignment = distinctBlocking.Length > 0
            ? (summaries.Any(s => s.AlignmentStatus is CadAlignmentStatus.Unresolved or CadAlignmentStatus.Blocked)
                ? CadAlignmentStatus.Blocked
                : CadAlignmentStatus.Unresolved)
            : (isFarOrigin || explicitFarSurvey)
                ? CadAlignmentStatus.Rebased
                : CadAlignmentStatus.Resolved;

        var requiresCoordAlignment = requireCoordinateAlignment ||
                                     isFarOrigin ||
                                     explicitFarSurvey ||
                                     loadedFiles.Count > 1 ||
                                     allXrefDiagnostics.Count > 0;

        var decision = new CadCoordinationDecision(
            CanBuild: distinctBlocking.Length == 0,
            RequiresCoordinateAlignment: requiresCoordAlignment,
            SharedOriginMm: internalOriginSurveyMm,
            TrueNorthAngleDeg: trueNorthAngleDeg,
            AlignmentStatus: overallAlignment,
            BlockingReasons: distinctBlocking,
            Files: summaries,
            XrefDiagnostics: allXrefDiagnostics);

        var planResolution = MultiStoryPlanResolver.Resolve(finalGraphs, decision, overrides, profileDefaults);
        decision = decision with
        {
            Regions = planResolution.Regions,
            LevelAssignments = planResolution.LevelAssignments
        };

        return new CoordinatedIngestionOutput(finalGraphs, decision);
    }

    private async Task<LoadedCadFile> LoadFileAsync(
        string path,
        int index,
        Dictionary<string, CadFileCoordinationOverride> overridesByPath,
        bool arabicCadNormalization,
        CadXrefCache sharedXrefCache,
        CancellationToken cancellationToken)
    {
        var fileNamespace = $"f{index}";
        overridesByPath.TryGetValue(path, out var fileOverride);

        var role = fileOverride?.Role ?? InferDefaultRole(path, index);
        var rawGraph = await ingestion.ImportRawAsync(path, arabicCadNormalization, cancellationToken).ConfigureAwait(false);
        var unitAnalysis = CadUnitAnalyzer.Analyze(
            rawGraph,
            fileOverride?.ExplicitMillimetersPerUnit,
            fileOverride?.KnownDistanceCheck,
            fileOverride?.ConfirmContradictoryUnits ?? false);

        var scaleTransform = new CadTransformSpec(
            unitAnalysis.EffectiveMillimetersPerUnit,
            new Point3(0, 0, 0),
            new Point3(0, 0, 0),
            0.0,
            IsRebased: false,
            unitAnalysis.InsUnits,
            unitAnalysis.Evidence);

        var scaledMmGraph = CadNormalizer.ApplyTransform(
            rawGraph,
            scaleTransform,
            normalizeArabic: arabicCadNormalization);

        var xrefResult = await CadXrefResolver.ResolveAsync(
            scaledMmGraph,
            path,
            fileNamespace,
            ingestion,
            candidate => ValidateTrustedXref(candidate),
            overridesByPath,
            arabicCadNormalization,
            sharedXrefCache,
            cancellationToken).ConfigureAwait(false);

        return new LoadedCadFile(
            FileId: fileNamespace,
            FileName: Path.GetFileName(path),
            Path: path,
            Role: role,
            Override: fileOverride,
            UnitAnalysis: unitAnalysis,
            WorldMmGraph: xrefResult.Graph,
            XrefResult: xrefResult);
    }

    private async Task<FirmProfileDefaults> LoadProfileDefaultsAsync(string? profilePath, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(profilePath))
        {
            return new FirmProfileDefaults();
        }

        var validatedProfilePath = paths.Validate(profilePath, PipelineFileRole.Profile);
        await using var stream = new FileStream(
            validatedProfilePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 4096,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        var loader = profileLoader ?? new FirmProfileLoader();
        var profile = await loader.LoadAsync(stream, cancellationToken).ConfigureAwait(false);
        return profile.Defaults ?? new FirmProfileDefaults();
    }

    private bool IsUnderHostDirectory(string candidateFullPath)
    {
        var full = Path.GetFullPath(candidateFullPath);
        return hostDirectories.Keys.Any(dir =>
            full.StartsWith(Path.TrimEndingDirectorySeparator(dir) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
    }

    private XrefPathValidationResult ValidateTrustedXref(string candidateFullPath)
    {
        try
        {
            var validated = paths.Validate(candidateFullPath, PipelineFileRole.Cad);
            return new XrefPathValidationResult(true, validated);
        }
        catch (UnauthorizedAccessException) when (IsUnderHostDirectory(candidateFullPath))
        {
            // Xrefs referenced by a user-selected drawing are host-derived, not UI-supplied, so trust that exact file only.
            if (!File.Exists(candidateFullPath)) return new XrefPathValidationResult(true, Path.GetFullPath(candidateFullPath));
            var extension = Path.GetExtension(candidateFullPath);
            if (!extension.Equals(".dwg", StringComparison.OrdinalIgnoreCase) && !extension.Equals(".dxf", StringComparison.OrdinalIgnoreCase))
                return new XrefPathValidationResult(false, null, "Xref has an unsupported extension.");
            try
            {
                paths.RegisterFile(PipelineFileRole.Cad, candidateFullPath);
                return new XrefPathValidationResult(true, paths.Validate(candidateFullPath, PipelineFileRole.Cad));
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                return new XrefPathValidationResult(false, null, ex.Message);
            }
        }
        catch (FileNotFoundException)
        {
            // Extension and root checks already passed inside TrustedPathGuard.Validate before checking leaf existence.
            return new XrefPathValidationResult(true, Path.GetFullPath(candidateFullPath));
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or DirectoryNotFoundException)
        {
            return new XrefPathValidationResult(false, null, ex.Message);
        }
    }

    private static Dictionary<string, CadFileCoordinationOverride> BuildOverrideMap(
        IReadOnlyList<CadFileCoordinationOverride>? overrides)
    {
        var map = new Dictionary<string, CadFileCoordinationOverride>(StringComparer.OrdinalIgnoreCase);
        if (overrides is null) return map;
        foreach (var item in overrides)
        {
            if (string.IsNullOrWhiteSpace(item.Path)) continue;
            var full = Path.GetFullPath(item.Path);
            map[full] = item with { Path = full };
        }
        return map;
    }

    private static CadFileRole InferDefaultRole(string path, int index)
    {
        var name = Path.GetFileName(path);
        if (name.Contains("xref", StringComparison.OrdinalIgnoreCase)) return CadFileRole.Xref;
        if (name.Contains("survey", StringComparison.OrdinalIgnoreCase) || name.Contains("site", StringComparison.OrdinalIgnoreCase))
            return CadFileRole.SiteSurvey;
        if (name.Contains("elev", StringComparison.OrdinalIgnoreCase)) return CadFileRole.Elevation;
        if (name.Contains("sect", StringComparison.OrdinalIgnoreCase)) return CadFileRole.Section;
        if (name.Contains("detail", StringComparison.OrdinalIgnoreCase)) return CadFileRole.Detail;
        if (name.Contains("ref", StringComparison.OrdinalIgnoreCase) || name.Contains("legend", StringComparison.OrdinalIgnoreCase))
            return CadFileRole.Reference;
        return index == 0 ? CadFileRole.PrimaryPlan : CadFileRole.FloorPlan;
    }

    private static int FindPrimaryIndex(LoadedCadFile[] files)
    {
        for (var i = 0; i < files.Length; i++)
            if (files[i].Role is CadFileRole.PrimaryPlan or CadFileRole.Building) return i;
        for (var i = 0; i < files.Length; i++)
            if (files[i].Role != CadFileRole.Xref) return i;
        return 0;
    }

    private sealed record LoadedCadFile(
        string FileId,
        string FileName,
        string Path,
        CadFileRole Role,
        CadFileCoordinationOverride? Override,
        CadUnitAnalysisResult UnitAnalysis,
        RawCadGraph WorldMmGraph,
        XrefResolutionResult XrefResult);
}
