using System.Globalization;
using Reviteer.Contracts;
using Reviteer.Ingestion.Features.AcadSharpImport;
using Reviteer.Ingestion.Features.Normalization;

namespace Reviteer.Ingestion.Features.XrefResolution;

public sealed record XrefPathValidationResult(bool IsTrusted, string? FullPath, string? ErrorMessage = null);

public sealed record XrefResolutionResult(
    RawCadGraph Graph,
    IReadOnlyList<CadXrefDiagnostic> Diagnostics,
    IReadOnlyList<string> BlockingReasons,
    int TotalXrefCount,
    int ResolvedXrefCount);

public static class CadXrefResolver
{
    public static async Task<XrefResolutionResult> ResolveAsync(
        RawCadGraph rootScaledMmGraph,
        string rootFilePath,
        string rootNamespace,
        ICadIngestionProvider ingestion,
        Func<string, XrefPathValidationResult> validateTrustedPath,
        IReadOnlyDictionary<string, CadFileCoordinationOverride>? overridesByPath = null,
        bool normalizeArabic = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rootScaledMmGraph);
        ArgumentException.ThrowIfNullOrWhiteSpace(rootFilePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(rootNamespace);
        ArgumentNullException.ThrowIfNull(ingestion);
        ArgumentNullException.ThrowIfNull(validateTrustedPath);

        var diagnostics = new List<CadXrefDiagnostic>();
        var blocking = new List<string>();
        var cache = new Dictionary<string, (RawCadGraph Raw, CadUnitAnalysisResult Units)>(StringComparer.OrdinalIgnoreCase);
        var fileNamespaces = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [Path.GetFullPath(rootFilePath)] = rootNamespace
        };

        var state = new ResolutionState(
            ingestion,
            validateTrustedPath,
            overridesByPath,
            normalizeArabic,
            cache,
            fileNamespaces,
            diagnostics,
            blocking);

        var rootFull = Path.GetFullPath(rootFilePath);
        var activeStack = new List<string> { rootFull };
        var activeSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { rootFull };

        var resolvedBlocks = new Dictionary<string, CadBlock>(StringComparer.Ordinal);
        AddNamespacedBlocks(rootScaledMmGraph.Blocks, rootNamespace, includeXrefBlocks: false, resolvedBlocks);

        var resolvedLayers = new Dictionary<string, CadLayer>(StringComparer.OrdinalIgnoreCase);
        foreach (var layer in rootScaledMmGraph.Layers)
        {
            resolvedLayers.TryAdd(layer.Name, layer);
        }

        var resolvedEntities = new List<CadEntity>();
        await ResolveEntitiesAsync(
            rootScaledMmGraph.Entities,
            rootScaledMmGraph.Blocks,
            rootFull,
            rootNamespace,
            rootNamespace,
            Affine2DWithZ.Identity,
            activeXrefPath: null,
            activeStack,
            activeSet,
            state,
            resolvedEntities,
            resolvedBlocks,
            resolvedLayers,
            cancellationToken).ConfigureAwait(false);

        var graph = rootScaledMmGraph with
        {
            FileNamespace = rootNamespace,
            Layers = resolvedLayers.Values.OrderBy(l => l.Name, StringComparer.Ordinal).ToArray(),
            Entities = resolvedEntities.ToArray(),
            Blocks = resolvedBlocks.Values.OrderBy(b => b.Name, StringComparer.Ordinal).ToArray()
        };

        return new XrefResolutionResult(
            graph,
            diagnostics,
            blocking.Distinct(StringComparer.Ordinal).ToArray(),
            state.TotalXrefCount,
            state.ResolvedXrefCount);
    }

    private static async Task ResolveEntitiesAsync(
        IReadOnlyList<CadEntity> entities,
        IReadOnlyList<CadBlock> currentFileBlocks,
        string hostFilePath,
        string hostFileNamespace,
        string occurrencePrefix,
        Affine2DWithZ worldTransform,
        string? activeXrefPath,
        List<string> activeStack,
        HashSet<string> activeSet,
        ResolutionState state,
        List<CadEntity> outputEntities,
        Dictionary<string, CadBlock> outputBlocks,
        Dictionary<string, CadLayer> outputLayers,
        CancellationToken cancellationToken)
    {
        var blocksByName = currentFileBlocks.ToDictionary(b => b.Name, StringComparer.OrdinalIgnoreCase);
        var hostDir = Path.GetDirectoryName(hostFilePath) ?? string.Empty;

        foreach (var entity in entities)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (entity.Type.Equals("INSERT", StringComparison.OrdinalIgnoreCase) &&
                ResolveXrefPath(entity, blocksByName) is { } rawXrefPath)
            {
                state.TotalXrefCount++;
                await ResolveSingleXrefAsync(
                    entity,
                    rawXrefPath,
                    blocksByName,
                    hostFilePath,
                    hostDir,
                    occurrencePrefix,
                    worldTransform,
                    activeStack,
                    activeSet,
                    state,
                    outputEntities,
                    outputBlocks,
                    outputLayers,
                    cancellationToken).ConfigureAwait(false);
                continue;
            }

            var projected = ProjectEntity(entity, hostFileNamespace, occurrencePrefix, worldTransform, activeXrefPath);
            outputEntities.Add(projected);
        }
    }

    private static async Task ResolveSingleXrefAsync(
        CadEntity insertEntity,
        string rawXrefPath,
        Dictionary<string, CadBlock> hostBlocks,
        string hostFilePath,
        string hostDir,
        string occurrencePrefix,
        Affine2DWithZ parentWorld,
        List<string> activeStack,
        HashSet<string> activeSet,
        ResolutionState state,
        List<CadEntity> outputEntities,
        Dictionary<string, CadBlock> outputBlocks,
        Dictionary<string, CadLayer> outputLayers,
        CancellationToken cancellationToken)
    {
        var hostFileName = Path.GetFileName(hostFilePath);
        if (!IsRelativePath(rawXrefPath))
        {
            var msg = $"XREF '{rawXrefPath}' in '{hostFileName}' is not a relative path and was blocked by trusted-path policy.";
            state.Diagnostics.Add(new CadXrefDiagnostic(
                "UntrustedXrefPath", "red", hostFileName, rawXrefPath,
                BlockName: insertEntity.BlockName, InsertId: insertEntity.Id, Message: msg));
            state.BlockingReasons.Add(msg);
            return;
        }

        string candidateFull;
        try
        {
            candidateFull = Path.GetFullPath(Path.Combine(hostDir, rawXrefPath));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            var msg = $"XREF '{rawXrefPath}' in '{hostFileName}' has invalid path syntax: {ex.Message}";
            state.Diagnostics.Add(new CadXrefDiagnostic(
                "UntrustedXrefPath", "red", hostFileName, rawXrefPath,
                BlockName: insertEntity.BlockName, InsertId: insertEntity.Id, Message: msg));
            state.BlockingReasons.Add(msg);
            return;
        }

        var trustCheck = state.ValidateTrustedPath(candidateFull);
        if (!trustCheck.IsTrusted || string.IsNullOrWhiteSpace(trustCheck.FullPath))
        {
            var msg = trustCheck.ErrorMessage ?? $"XREF '{rawXrefPath}' resolves outside trusted CAD roots.";
            state.Diagnostics.Add(new CadXrefDiagnostic(
                "UntrustedXrefPath", "red", hostFileName, rawXrefPath, ResolvedPath: candidateFull,
                BlockName: insertEntity.BlockName, InsertId: insertEntity.Id, Message: msg));
            state.BlockingReasons.Add(msg);
            return;
        }

        var resolvedPath = trustCheck.FullPath;
        if (!File.Exists(resolvedPath))
        {
            var msg = $"Missing relative XREF '{rawXrefPath}' (expected at '{resolvedPath}') referenced by '{hostFileName}'.";
            state.Diagnostics.Add(new CadXrefDiagnostic(
                "MissingXref", "red", hostFileName, rawXrefPath, ResolvedPath: resolvedPath,
                BlockName: insertEntity.BlockName, InsertId: insertEntity.Id, Message: msg));
            state.BlockingReasons.Add(msg);
            return;
        }

        if (!activeSet.Add(resolvedPath))
        {
            var cycleChain = activeStack.Append(resolvedPath).Select(Path.GetFileName).ToArray()!;
            var msg = $"Cyclic XREF reference detected: {string.Join(" -> ", cycleChain)}.";
            state.Diagnostics.Add(new CadXrefDiagnostic(
                "XrefCycle", "red", hostFileName, rawXrefPath, ResolvedPath: resolvedPath,
                BlockName: insertEntity.BlockName, InsertId: insertEntity.Id, Chain: cycleChain!, Message: msg));
            state.BlockingReasons.Add(msg);
            return;
        }

        activeStack.Add(resolvedPath);
        try
        {
            var (xrefRaw, unitAnalysis) = await LoadXrefAsync(resolvedPath, state, cancellationToken).ConfigureAwait(false);
            if (unitAnalysis.BlockingReasons.Count > 0)
            {
                foreach (var reason in unitAnalysis.BlockingReasons)
                {
                    state.BlockingReasons.Add($"XREF '{Path.GetFileName(resolvedPath)}': {reason}");
                }
            }

            var xrefNs = state.GetOrAssignFileNamespace(resolvedPath);
            var xrefOccurrenceIndex = ++state.OccurrenceCounter;
            var childOccurrencePrefix = $"{occurrencePrefix}>x{xrefOccurrenceIndex.ToString(CultureInfo.InvariantCulture)}";

            var xrefScale = unitAnalysis.EffectiveMillimetersPerUnit;
            var scaledXref = CadNormalizer.ApplyTransform(
                xrefRaw,
                new CadTransformSpec(xrefScale, new(0, 0, 0), new(0, 0, 0), 0, false, unitAnalysis.InsUnits, unitAnalysis.Evidence),
                normalizeArabic: state.NormalizeArabic);

            foreach (var layer in scaledXref.Layers)
            {
                outputLayers.TryAdd(layer.Name, layer);
            }

            AddNamespacedBlocks(scaledXref.Blocks, xrefNs, includeXrefBlocks: false, outputBlocks);

            hostBlocks.TryGetValue(insertEntity.BlockName ?? string.Empty, out var hostBlock);
            var hostBlockBase = hostBlock?.BasePoint ?? new Point3(0, 0, 0);
            var xrefOriginMm = new Point3(
                xrefRaw.Origin.X * xrefScale,
                xrefRaw.Origin.Y * xrefScale,
                xrefRaw.Origin.Z * xrefScale);
            var combinedBase = new Point3(
                hostBlockBase.X + xrefOriginMm.X,
                hostBlockBase.Y + xrefOriginMm.Y,
                hostBlockBase.Z + xrefOriginMm.Z);

            var localInsert = Affine2DWithZ.FromInsert(insertEntity, combinedBase);
            var childWorld = parentWorld.Compose(localInsert);

            state.ResolvedXrefCount++;
            state.Diagnostics.Add(new CadXrefDiagnostic(
                "Resolved",
                "info",
                hostFileName,
                rawXrefPath,
                ResolvedPath: resolvedPath,
                BlockName: insertEntity.BlockName,
                InsertId: insertEntity.Id,
                Chain: activeStack.Select(Path.GetFileName).ToArray()!,
                Message: $"Resolved '{rawXrefPath}' ({unitAnalysis.DetectedUnitLabel}, {xrefScale:G6} mm/unit) into '{xrefNs}'."));

            await ResolveEntitiesAsync(
                scaledXref.Entities,
                scaledXref.Blocks,
                resolvedPath,
                xrefNs,
                childOccurrencePrefix,
                childWorld,
                rawXrefPath,
                activeStack,
                activeSet,
                state,
                outputEntities,
                outputBlocks,
                outputLayers,
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            activeStack.RemoveAt(activeStack.Count - 1);
            activeSet.Remove(resolvedPath);
        }
    }

    private static async Task<(RawCadGraph Raw, CadUnitAnalysisResult Units)> LoadXrefAsync(
        string resolvedPath,
        ResolutionState state,
        CancellationToken cancellationToken)
    {
        if (state.Cache.TryGetValue(resolvedPath, out var cached))
            return cached;

        var raw = await state.Ingestion.ImportRawAsync(resolvedPath, state.NormalizeArabic, cancellationToken).ConfigureAwait(false);
        CadFileCoordinationOverride? over = null;
        state.OverridesByPath?.TryGetValue(resolvedPath, out over);
        var unitAnalysis = CadUnitAnalyzer.Analyze(
            raw,
            over?.ExplicitMillimetersPerUnit,
            over?.KnownDistanceCheck,
            over?.ConfirmContradictoryUnits ?? false);

        var entry = (raw, unitAnalysis);
        state.Cache[resolvedPath] = entry;
        return entry;
    }

    private static void AddNamespacedBlocks(
        IReadOnlyList<CadBlock> blocks,
        string fileNamespace,
        bool includeXrefBlocks,
        Dictionary<string, CadBlock> outputBlocks)
    {
        foreach (var block in blocks)
        {
            if (!includeXrefBlocks && !string.IsNullOrWhiteSpace(block.XrefPath))
                continue;

            var namespacedName = NamespaceBlockName(fileNamespace, block.Name);
            if (outputBlocks.ContainsKey(namespacedName))
                continue;

            var nsEntities = block.Entities.Select((e, idx) => e with
            {
                Id = $"{fileNamespace}:b:{block.Name}:{idx}:{e.Id}",
                SourceFileId = fileNamespace,
                OriginalSourceId = e.OriginalSourceId ?? e.Id,
                BlockName = e.BlockName is null ? null : NamespaceBlockName(fileNamespace, e.BlockName)
            }).ToArray();

            outputBlocks[namespacedName] = block with
            {
                Name = namespacedName,
                SourceFileId = fileNamespace,
                OriginalBlockName = block.OriginalBlockName ?? block.Name,
                Entities = nsEntities
            };
        }
    }

    private static CadEntity ProjectEntity(
        CadEntity entity,
        string fileNamespace,
        string occurrencePrefix,
        Affine2DWithZ transform,
        string? xrefPath)
    {
        var isInsert = entity.Type.Equals("INSERT", StringComparison.OrdinalIgnoreCase);
        var isArc = entity.Type.Equals("ARC", StringComparison.OrdinalIgnoreCase);
        var isCircleOrArc = isArc || entity.Type.Equals("CIRCLE", StringComparison.OrdinalIgnoreCase);
        var uniformScale = transform.UniformXYScale;

        double? rotationDeg = entity.RotationDeg;
        if (entity.RotationDeg.HasValue)
            rotationDeg = CadCoordinateTransform.NormalizeAngleDeg(entity.RotationDeg.Value + transform.RotationDeg);

        Point3? insertScale = entity.Scale;
        if (isInsert)
        {
            var sx = (entity.Scale?.X is > 0 or < 0 ? entity.Scale.X : 1.0) * transform.ScaleX;
            var sy = (entity.Scale?.Y is > 0 or < 0 ? entity.Scale.Y : 1.0) * transform.ScaleY;
            var sz = (entity.Scale?.Z is > 0 or < 0 ? entity.Scale.Z : 1.0) * transform.Sz;
            insertScale = new Point3(sx, sy, sz);
        }

        return entity with
        {
            Id = $"{occurrencePrefix}:{entity.Id}",
            SourceFileId = fileNamespace,
            OriginalSourceId = entity.OriginalSourceId ?? entity.Id,
            XrefPath = xrefPath ?? entity.XrefPath,
            BlockName = isInsert && !string.IsNullOrWhiteSpace(entity.BlockName)
                ? NamespaceBlockName(fileNamespace, entity.BlockName)
                : entity.BlockName,
            Points = entity.Points.Select(transform.Apply).ToArray(),
            RadiusMm = isCircleOrArc && entity.RadiusMm.HasValue ? entity.RadiusMm.Value * uniformScale : entity.RadiusMm,
            TextHeightMm = entity.TextHeightMm.HasValue ? entity.TextHeightMm.Value * uniformScale : entity.TextHeightMm,
            StartAngleDeg = isArc && entity.StartAngleDeg.HasValue
                ? CadCoordinateTransform.NormalizeAngleDeg(entity.StartAngleDeg.Value + transform.RotationDeg)
                : entity.StartAngleDeg,
            EndAngleDeg = isArc && entity.EndAngleDeg.HasValue
                ? CadCoordinateTransform.NormalizeAngleDeg(entity.EndAngleDeg.Value + transform.RotationDeg)
                : entity.EndAngleDeg,
            RotationDeg = rotationDeg,
            Scale = insertScale,
            Attributes = entity.Attributes?.Select((a, idx) => a with
            {
                Id = string.IsNullOrWhiteSpace(a.Id) ? $"{occurrencePrefix}:{entity.Id}:attr:{idx}" : $"{occurrencePrefix}:{a.Id}",
                Position = a.Position is null ? null : transform.Apply(a.Position),
                RotationDeg = a.RotationDeg.HasValue
                    ? CadCoordinateTransform.NormalizeAngleDeg(a.RotationDeg.Value + transform.RotationDeg)
                    : null,
                TextHeightMm = a.TextHeightMm.HasValue ? a.TextHeightMm.Value * uniformScale : a.TextHeightMm
            }).ToArray()
        };
    }

    public static string NamespaceBlockName(string fileNamespace, string blockName) =>
        $"{fileNamespace}::{blockName}";

    private static string? ResolveXrefPath(CadEntity entity, Dictionary<string, CadBlock> blocksByName)
    {
        if (!string.IsNullOrWhiteSpace(entity.XrefPath))
            return entity.XrefPath;
        if (!string.IsNullOrWhiteSpace(entity.BlockName) &&
            blocksByName.TryGetValue(entity.BlockName, out var blk) &&
            !string.IsNullOrWhiteSpace(blk.XrefPath))
        {
            return blk.XrefPath;
        }
        return null;
    }

    private static bool IsRelativePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        if (Path.IsPathRooted(path)) return false;
        if (path.StartsWith('\\') || path.StartsWith('/')) return false;
        if (path.Contains(':', StringComparison.Ordinal)) return false;
        return true;
    }

    private sealed class ResolutionState(
        ICadIngestionProvider ingestion,
        Func<string, XrefPathValidationResult> validateTrustedPath,
        IReadOnlyDictionary<string, CadFileCoordinationOverride>? overridesByPath,
        bool normalizeArabic,
        Dictionary<string, (RawCadGraph Raw, CadUnitAnalysisResult Units)> cache,
        Dictionary<string, string> fileNamespaces,
        List<CadXrefDiagnostic> diagnostics,
        List<string> blockingReasons)
    {
        private int _fileCounter;
        public ICadIngestionProvider Ingestion { get; } = ingestion;
        public Func<string, XrefPathValidationResult> ValidateTrustedPath { get; } = validateTrustedPath;
        public IReadOnlyDictionary<string, CadFileCoordinationOverride>? OverridesByPath { get; } = overridesByPath;
        public bool NormalizeArabic { get; } = normalizeArabic;
        public Dictionary<string, (RawCadGraph Raw, CadUnitAnalysisResult Units)> Cache { get; } = cache;
        public List<CadXrefDiagnostic> Diagnostics { get; } = diagnostics;
        public List<string> BlockingReasons { get; } = blockingReasons;
        public int TotalXrefCount { get; set; }
        public int ResolvedXrefCount { get; set; }
        public int OccurrenceCounter { get; set; }

        public string GetOrAssignFileNamespace(string canonicalPath)
        {
            if (fileNamespaces.TryGetValue(canonicalPath, out var existing))
                return existing;

            string ns;
            do
            {
                _fileCounter++;
                ns = $"f{_fileCounter}";
            } while (fileNamespaces.Values.Contains(ns, StringComparer.Ordinal));

            fileNamespaces[canonicalPath] = ns;
            return ns;
        }
    }

    private readonly record struct Affine2DWithZ(double A, double B, double C, double D, double Tx, double Ty, double Sz, double Tz)
    {
        public static Affine2DWithZ Identity => new(1, 0, 0, 1, 0, 0, 1, 0);

        public double RotationDeg => Math.Atan2(C, A) * 180.0 / Math.PI;
        public double ScaleX => Math.Sqrt(A * A + C * C);
        public double ScaleY
        {
            get
            {
                var mag = Math.Sqrt(B * B + D * D);
                var det = A * D - B * C;
                return det < 0 ? -mag : mag;
            }
        }
        public double UniformXYScale => Math.Max(ScaleX, Math.Abs(ScaleY));

        public static Affine2DWithZ FromInsert(CadEntity insert, Point3 basePointMm)
        {
            var p = insert.Points.Count > 0 ? insert.Points[0] : new Point3(0, 0, 0);
            var sx = insert.Scale?.X is > 0 or < 0 ? insert.Scale.X : 1.0;
            var sy = insert.Scale?.Y is > 0 or < 0 ? insert.Scale.Y : 1.0;
            var sz = insert.Scale?.Z is > 0 or < 0 ? insert.Scale.Z : 1.0;
            var rad = (insert.RotationDeg ?? 0) * Math.PI / 180.0;
            var a = Math.Cos(rad) * sx;
            var b = -Math.Sin(rad) * sy;
            var c = Math.Sin(rad) * sx;
            var d = Math.Cos(rad) * sy;
            var tx = p.X - a * basePointMm.X - b * basePointMm.Y;
            var ty = p.Y - c * basePointMm.X - d * basePointMm.Y;
            var tz = p.Z - sz * basePointMm.Z;
            return new Affine2DWithZ(a, b, c, d, tx, ty, sz, tz);
        }

        public Affine2DWithZ Compose(Affine2DWithZ inner) => new(
            A * inner.A + B * inner.C,
            A * inner.B + B * inner.D,
            C * inner.A + D * inner.C,
            C * inner.B + D * inner.D,
            A * inner.Tx + B * inner.Ty + Tx,
            C * inner.Tx + D * inner.Ty + Ty,
            Sz * inner.Sz,
            Sz * inner.Tz + Tz);

        public Point3 Apply(Point3 pt) => new(
            Clean(A * pt.X + B * pt.Y + Tx),
            Clean(C * pt.X + D * pt.Y + Ty),
            Clean(Sz * pt.Z + Tz));

        private static double Clean(double v) => Math.Abs(v) < 1e-12 ? 0 : v;
    }
}
