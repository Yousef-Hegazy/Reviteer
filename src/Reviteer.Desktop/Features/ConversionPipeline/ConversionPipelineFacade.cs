using System.Threading.Channels;
using Reviteer.Contracts;
using Reviteer.Enrichment.Features.PreflightDiagnostics;

namespace Reviteer.Desktop.Features.ConversionPipeline;

public sealed record ConversionRequest(IReadOnlyList<string> CadPaths, string ProfilePath, string? TemplatePath, string OutputPath);
public sealed record ConversionProgress(string Stage, int Percent);
public sealed record HeightDiagnostic(string ElementId, HeightSourceTier Source, double HeightMm);
public sealed record ConversionResult(BuildRevitModelResponse Build, IReadOnlyList<string> Warnings)
{
    public IReadOnlyList<HeightDiagnostic> Heights { get; init; } = [];
    public IReadOnlyList<PreflightDiagnostic> Preflight { get; init; } = [];
}

public interface IConversionStages
{
    Task<IReadOnlyList<RawCadGraph>> IngestAsync(IReadOnlyList<string> paths, CancellationToken token);
    Task<(SemanticBuildingModel Model, IReadOnlyList<string> Warnings, IReadOnlyList<PreflightDiagnostic> Preflight)> BuildModelAsync(IReadOnlyList<RawCadGraph> graphs, string profilePath, CancellationToken token);
    Task<BuildRevitModelResponse> BuildRevitAsync(SemanticBuildingModel model, string? templatePath, string output, CancellationToken token);
}

public sealed class ConversionPipelineFacade(TrustedPathGuard paths, IConversionStages stages)
{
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
                await channel.Writer.WriteAsync(new("Ingestion", 0), cancellationToken).ConfigureAwait(false);
                var graphs = await stages.IngestAsync(cad, cancellationToken).ConfigureAwait(false);
                await channel.Writer.WriteAsync(new("Geometry", 25), cancellationToken).ConfigureAwait(false);
                var (model, warnings, preflight) = await stages.BuildModelAsync(graphs, profile, cancellationToken).ConfigureAwait(false);
                await channel.Writer.WriteAsync(new("Enrichment", 50), cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                // Recheck immediately before passing file names to the separate Revit process.
                output = paths.Validate(output, PipelineFileRole.Output);
                if (template is not null) template = paths.Validate(template, PipelineFileRole.Template);
                await channel.Writer.WriteAsync(new("RevitBridge", 75), cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                // The existing pipe protocol cannot cancel an already dispatched Revit transaction.
                // Keep waiting for its actual outcome rather than reporting a false cancellation.
                var result = await stages.BuildRevitAsync(model, template, output, CancellationToken.None).ConfigureAwait(false);
                if (result.Succeeded) await channel.Writer.WriteAsync(new("Complete", 100), CancellationToken.None).ConfigureAwait(false);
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
}
