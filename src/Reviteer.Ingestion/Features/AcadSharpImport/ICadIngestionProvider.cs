using Reviteer.Contracts;

namespace Reviteer.Ingestion.Features.AcadSharpImport;

public interface ICadIngestionProvider
{
    Task<RawCadGraph> ImportAsync(string path, double? unitlessMillimetersPerUnit = null, CancellationToken cancellationToken = default);

    Task<RawCadGraph> ImportAsync(string path, double? unitlessMillimetersPerUnit, bool normalizeArabic, CancellationToken cancellationToken = default) =>
        ImportAsync(path, unitlessMillimetersPerUnit, cancellationToken);
}
