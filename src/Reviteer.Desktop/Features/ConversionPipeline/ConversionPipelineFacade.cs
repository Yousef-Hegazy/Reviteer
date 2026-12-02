using System.Threading.Channels;
using Reviteer.Contracts;
using Reviteer.Enrichment.Features.PreflightDiagnostics;

namespace Reviteer.Desktop.Features.ConversionPipeline;

public sealed record ConversionRequest(
    IReadOnlyList<string> CadPaths,
    string ProfilePath,
    string? TemplatePath,
    string OutputPath,
    bool OverwriteExisting = false,
    bool ArabicCadNormalization = true,
    IReadOnlyList<CadFileCoordinationOverride>? CoordinationOverrides = null,
    bool RequireCoordinateAlignment = false);
public sealed record ConversionProgress(string Stage, int Percent);
public sealed record HeightDiagnostic(string ElementId, HeightSourceTier Source, double HeightMm);
public sealed record ConversionResult(BuildRevitModelResponse Build, IReadOnlyList<string> Warnings)
{
    public IReadOnlyList<HeightDiagnostic> Heights { get; init; } = [];
    public IReadOnlyList<PreflightDiagnostic> Preflight { get; init; } = [];
}

public sealed class OutputFileExistsException(string outputPath)
    : InvalidOperationException($"OUTPUT_FILE_EXISTS: Output file already exists at '{outputPath}'. Choose a separate output path or explicitly allow overwriting.")
{
    public string OutputPath { get; } = outputPath;
}

public interface IConversionStages
{
    Task<IReadOnlyList<RawCadGraph>> IngestAsync(IReadOnlyList<string> paths, CancellationToken token);
    Task<IReadOnlyList<RawCadGraph>> IngestAsync(IReadOnlyList<string> paths, bool arabicCadNormalization, CancellationToken token) =>
        IngestAsync(paths, token);
    Task<(SemanticBuildingModel Model, IReadOnlyList<string> Warnings, IReadOnlyList<PreflightDiagnostic> Preflight)> BuildModelAsync(IReadOnlyList<RawCadGraph> graphs, string profilePath, ConversionOverrides settings, CancellationToken token);
    async Task<(SemanticBuildingModel Model, IReadOnlyList<string> Warnings, IReadOnlyList<PreflightDiagnostic> Preflight, IReadOnlyList<CadTextPreviewDiagnostic> TextDiagnostics)> BuildPreviewModelAsync(IReadOnlyList<RawCadGraph> graphs, string profilePath, ConversionOverrides settings, CancellationToken token)
    {
        var (model, warnings, preflight) = await BuildModelAsync(graphs, profilePath, settings, token).ConfigureAwait(false);
        var textResult = CadTextExtractor.Apply(graphs, model, settings, _ => "Unmapped", token);
        return (textResult.Model, warnings, preflight, textResult.Diagnostics);
    }
    async Task<(SemanticBuildingModel Model, IReadOnlyList<string> Warnings, IReadOnlyList<PreflightDiagnostic> Preflight, IReadOnlyList<LevelStackPreviewItem> LevelAssignments)> BuildModelWithCoordinationAsync(
        IReadOnlyList<RawCadGraph> graphs,
        string profilePath,
        ConversionOverrides settings,
        CadCoordinationDecision? coordinationDecision,
        IReadOnlyList<CadFileCoordinationOverride>? coordinationOverrides,
        CancellationToken token)
    {
        var (model, warnings, preflight) = await BuildModelAsync(graphs, profilePath, settings, token).ConfigureAwait(false);
        return (model, warnings, preflight, coordinationDecision?.LevelAssignments ?? []);
    }
    async Task<(SemanticBuildingModel Model, IReadOnlyList<string> Warnings, IReadOnlyList<PreflightDiagnostic> Preflight, IReadOnlyList<CadTextPreviewDiagnostic> TextDiagnostics, IReadOnlyList<LevelStackPreviewItem> LevelAssignments)> BuildPreviewModelWithCoordinationAsync(
        IReadOnlyList<RawCadGraph> graphs,
        string profilePath,
        ConversionOverrides settings,
        CadCoordinationDecision? coordinationDecision,
        IReadOnlyList<CadFileCoordinationOverride>? coordinationOverrides,
        CancellationToken token)
    {
        var (model, warnings, preflight, textDiagnostics) = await BuildPreviewModelAsync(graphs, profilePath, settings, token).ConfigureAwait(false);
        return (model, warnings, preflight, textDiagnostics, coordinationDecision?.LevelAssignments ?? []);
    }
    async Task<(IReadOnlyList<RawCadGraph> Graphs, CadCoordinationDecision Decision)> IngestCoordinatedAsync(ConversionRequest request, CancellationToken token)
    {
        var graphs = await IngestAsync(request.CadPaths, request.ArabicCadNormalization, token).ConfigureAwait(false);
        return (graphs, new CadCoordinationDecision(
            CanBuild: true,
            RequiresCoordinateAlignment: false,
            SharedOriginMm: new Point3(0, 0, 0),
            TrueNorthAngleDeg: 0,
            AlignmentStatus: CadAlignmentStatus.Resolved,
            BlockingReasons: [],
            Files: [],
            XrefDiagnostics: []));
    }
    Task<BuildRevitModelResponse> BuildRevitAsync(SemanticBuildingModel model, string? templatePath, string output, ConversionOverrides settings, CancellationToken token);
    Task<BuildRevitModelResponse> BuildRevitAsync(SemanticBuildingModel model, string? templatePath, string output, ConversionOverrides settings, bool overwriteExisting, CancellationToken token) =>
        BuildRevitAsync(model, templatePath, output, settings, token);
}

public sealed record ConversionPreview(
    RawCadGraph RawCadGraph,
    SemanticBuildingModel SemanticModel,
    IReadOnlyList<PreflightDiagnostic> Diagnostics,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<CadTextPreviewDiagnostic>? TextDiagnostics = null,
    CadCoordinationDecision? Coordination = null);

public sealed class ConversionPipelineFacade(TrustedPathGuard paths, IConversionStages stages, OverrideStore? overrides = null)
{
    public Task<ConversionPreview> PreviewAsync(ConversionRequest request, CancellationToken cancellationToken = default) => Task.Run(async () =>
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.CadPaths is null || request.CadPaths.Count == 0) throw new ArgumentException("At least one CAD file is required.");
        var cad = request.CadPaths.Select(path => paths.Validate(path, PipelineFileRole.Cad)).ToArray();
        var profile = paths.Validate(request.ProfilePath, PipelineFileRole.Profile);
        if (request.TemplatePath is not null) paths.Validate(request.TemplatePath, PipelineFileRole.Template);
        paths.Validate(request.OutputPath, PipelineFileRole.Output);
        var coordinatedRequest = request with { CadPaths = cad };
        var (graphs, coordination) = await stages.IngestCoordinatedAsync(coordinatedRequest, cancellationToken).ConfigureAwait(false);
        var settings = overrides is null ? ConversionOverrides.Empty : await overrides.LoadAsync(request, cancellationToken).ConfigureAwait(false);
        var (model, warnings, diagnostics, textDiagnostics, levelAssignments) = await stages.BuildPreviewModelWithCoordinationAsync(graphs, profile, settings, coordination, request.CoordinationOverrides, cancellationToken).ConfigureAwait(false);
        if (levelAssignments.Count > 0)
        {
            coordination = coordination with { LevelAssignments = levelAssignments };
        }
        model = ApplyCoordinationToModel(model, coordination);
        var combinedWarnings = warnings.Concat(coordination.BlockingReasons).Distinct(StringComparer.Ordinal).ToArray();
        var first = graphs.Count > 0 ? graphs[0] : new RawCadGraph();
        var combined = first with { Layers = graphs.SelectMany(g => g.Layers).ToArray(), Entities = graphs.SelectMany(g => g.Entities).ToArray(), Blocks = graphs.SelectMany(g => g.Blocks).ToArray() };
        return new ConversionPreview(combined, model, diagnostics, combinedWarnings, textDiagnostics, coordination);
    }, cancellationToken);

    public async Task<ConversionResult> ConvertAsync(ConversionRequest request, IProgress<ConversionProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var channel = Channel.CreateUnbounded<ConversionProgress>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
        var reader = Task.Run(async () =>
        {
            await foreach (var item in channel.Reader.ReadAllAsync().ConfigureAwait(false)) progress?.Report(item);
        }, CancellationToken.None);
        try
        {
            return await Task.Run(async () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (request.CadPaths is null || request.CadPaths.Count == 0) throw new ArgumentException("At least one CAD file is required.", nameof(request));
                var cad = request.CadPaths.Select(path => paths.Validate(path, PipelineFileRole.Cad)).ToArray();
                var profile = paths.Validate(request.ProfilePath, PipelineFileRole.Profile);
                var template = request.TemplatePath is null ? null : paths.Validate(request.TemplatePath, PipelineFileRole.Template);
                var output = paths.Validate(request.OutputPath, PipelineFileRole.Output);
                if (!request.OverwriteExisting && File.Exists(output))
                    throw new OutputFileExistsException(output);
                await channel.Writer.WriteAsync(new("Ingestion", 0), cancellationToken).ConfigureAwait(false);
                var coordinatedRequest = request with { CadPaths = cad };
                var (graphs, coordination) = await stages.IngestCoordinatedAsync(coordinatedRequest, cancellationToken).ConfigureAwait(false);
                if (!coordination.CanBuild)
                    throw new CoordinationBlockedException(coordination);
                await channel.Writer.WriteAsync(new("Geometry", 25), cancellationToken).ConfigureAwait(false);
                var settings = overrides is null ? ConversionOverrides.Empty : await overrides.LoadAsync(request, cancellationToken).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(settings.Tier2?.TemplatePath)) template = paths.Validate(settings.Tier2.TemplatePath, PipelineFileRole.Template);
                var (model, warnings, preflight, _) = await stages.BuildModelWithCoordinationAsync(graphs, profile, settings, coordination, request.CoordinationOverrides, cancellationToken).ConfigureAwait(false);
                model = ApplyCoordinationToModel(model, coordination);
                if (model.Walls.Count == 0 && model.Openings.Count == 0 && model.Columns.Count == 0 && model.FloorSlabs.Count == 0 && model.Roofs.Count == 0)
                    throw new InvalidOperationException("NO_MAPPED_ELEMENTS");
                await channel.Writer.WriteAsync(new("Enrichment", 50), cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                // Recheck immediately before passing file names to the separate Revit process.
                output = paths.Validate(output, PipelineFileRole.Output);
                if (!request.OverwriteExisting && File.Exists(output))
                    throw new OutputFileExistsException(output);
                if (template is not null) template = paths.Validate(template, PipelineFileRole.Template);
                await channel.Writer.WriteAsync(new("RevitBridge", 75), cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                // The existing pipe protocol cannot cancel an already dispatched Revit transaction.
                // Keep waiting for its actual outcome rather than reporting a false cancellation.
                var result = await stages.BuildRevitAsync(model, template, output, settings, request.OverwriteExisting, CancellationToken.None).ConfigureAwait(false);
                if (result.Succeeded)
                {
                    var hasUnresolvedSourceContent =
                        preflight.Any(p => p.Severity != PreflightSeverity.Green) ||
                        warnings.Any(w =>
                            w.StartsWith("Unmapped layer:", StringComparison.OrdinalIgnoreCase) ||
                            w.StartsWith("Unhosted opening:", StringComparison.OrdinalIgnoreCase) ||
                            w.StartsWith("Curved polyline skipped:", StringComparison.OrdinalIgnoreCase)) ||
                        (settings.ExcludedElementIds is { Count: > 0 });
                    if (hasUnresolvedSourceContent && result.Outcome == BuildOutcome.Usable)
                    {
                        result = result with { Outcome = BuildOutcome.Partial };
                    }
                    await channel.Writer.WriteAsync(new("Complete", 100), CancellationToken.None).ConfigureAwait(false);
                }
                return new ConversionResult(result, warnings)
                {
                    Preflight = preflight,
                    Heights = model.Walls.Select(x => new HeightDiagnostic(x.Id, x.HeightSource, x.HeightMm))
                        .Concat(model.Columns.Select(x => new HeightDiagnostic(x.Id, x.HeightSource, x.HeightMm)))
                        .Concat(model.Openings.Select(x => new HeightDiagnostic(x.Id, x.HeightSource, x.HeightMm)))
                        .OrderBy(x => x.ElementId, StringComparer.Ordinal).ToArray()
                };
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            channel.Writer.TryComplete();
            await reader.ConfigureAwait(false);
        }
    }

    private static SemanticBuildingModel ApplyCoordinationToModel(SemanticBuildingModel model, CadCoordinationDecision coordination)
    {
        if (coordination.Files.Count == 0)
            return model;

        var primary = coordination.Files.FirstOrDefault(f => f.Role == CadFileRole.PrimaryPlan) ?? coordination.Files[0];
        return model with
        {
            ProjectInfo = model.ProjectInfo with
            {
                SharedOriginMm = coordination.SharedOriginMm,
                TrueNorthAngleDeg = coordination.TrueNorthAngleDeg,
                ReferenceTransform = primary.Transform
            }
        };
    }
}
