using Microsoft.Extensions.Logging;
using Reviteer.Contracts;
using Reviteer.Ingestion.Features.AcadSharpImport;

namespace Reviteer.Ingestion.Features.FallbackChain;

public sealed partial class FallbackIngestionProvider(ICadIngestionProvider primary, LocalFallbackChain chain, ILogger<FallbackIngestionProvider> logger) : ICadIngestionProvider
{
    public Task<RawCadGraph> ImportAsync(string path, double? unitlessMillimetersPerUnit = null, CancellationToken cancellationToken = default) =>
        ImportAsync(path, unitlessMillimetersPerUnit, normalizeArabic: true, cancellationToken);

    public async Task<RawCadGraph> ImportAsync(string path, double? unitlessMillimetersPerUnit, bool normalizeArabic, CancellationToken cancellationToken = default)
    {
        try
        {
            return await primary.ImportAsync(path, unitlessMillimetersPerUnit, normalizeArabic, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (IsDwgParseFailure(path, error))
        {
            var graph = await chain.TryConvertAsync<RawCadGraph>(path, async (dxf, converter, token) =>
            {
                try
                {
                    var converted = await primary.ImportAsync(dxf, unitlessMillimetersPerUnit, normalizeArabic, token).ConfigureAwait(false);
                    LogConverter(logger, converter.Kind, path);
                    return converted with { SourceFileName = Path.GetFileName(path), SourceFilePath = Path.GetFullPath(path) };
                }
                catch (Exception parseError) when (parseError is InvalidDataException or EndOfStreamException or NotSupportedException or DwgParseException)
                {
                    return null;
                }
            }, cancellationToken).ConfigureAwait(false);
            return graph ?? throw new InvalidDataException("DWG import failed and no local converter succeeded. Install AutoCAD or ODA File Converter, or re-export the drawing as DXF and import it again.", error);
        }
    }

    public async Task<RawCadGraph> ImportRawAsync(string path, bool normalizeArabic = true, CancellationToken cancellationToken = default)
    {
        try
        {
            return await primary.ImportRawAsync(path, normalizeArabic, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (IsDwgParseFailure(path, error))
        {
            var graph = await chain.TryConvertAsync<RawCadGraph>(path, async (dxf, converter, token) =>
            {
                try
                {
                    var converted = await primary.ImportRawAsync(dxf, normalizeArabic, token).ConfigureAwait(false);
                    LogConverter(logger, converter.Kind, path);
                    return converted with { SourceFileName = Path.GetFileName(path), SourceFilePath = Path.GetFullPath(path) };
                }
                catch (Exception parseError) when (parseError is InvalidDataException or EndOfStreamException or NotSupportedException or DwgParseException)
                {
                    return null;
                }
            }, cancellationToken).ConfigureAwait(false);
            return graph ?? throw new InvalidDataException("DWG import failed and no local converter succeeded. Install AutoCAD or ODA File Converter, or re-export the drawing as DXF and import it again.", error);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "CAD fallback conversion used {ConverterKind} for {SourceFileName}")]
    private static partial void LogConverter(ILogger logger, ConverterKind converterKind, string sourceFileName);

    private static bool IsDwgParseFailure(string path, Exception error) =>
        string.Equals(Path.GetExtension(path), ".dwg", StringComparison.OrdinalIgnoreCase) &&
        error is not OperationCanceledException && !CadLimitExceeded.Is(error) &&
        (error is DwgParseException or NotSupportedException ||
         (error is InvalidDataException or EndOfStreamException && error.StackTrace?.Contains("ACadSharp", StringComparison.Ordinal) == true));
}
