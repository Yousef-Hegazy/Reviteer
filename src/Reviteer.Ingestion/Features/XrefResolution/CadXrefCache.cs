using System.Collections.Concurrent;
using Reviteer.Contracts;
using Reviteer.Ingestion.Features.Normalization;

namespace Reviteer.Ingestion.Features.XrefResolution;

/// <summary>
/// Thread-safe parse cache shared across coordinated files so an XREF referenced by several drawings is parsed once.
/// Concurrent requests for the same path await a single in-flight load.
/// </summary>
public sealed class CadXrefCache
{
    private readonly ConcurrentDictionary<string, Lazy<Task<(RawCadGraph Raw, CadUnitAnalysisResult Units)>>> _entries =
        new(StringComparer.OrdinalIgnoreCase);

    public async Task<(RawCadGraph Raw, CadUnitAnalysisResult Units)> GetOrLoadAsync(
        string resolvedPath,
        Func<Task<(RawCadGraph Raw, CadUnitAnalysisResult Units)>> loader)
    {
        ArgumentNullException.ThrowIfNull(loader);
        var lazy = _entries.GetOrAdd(
            resolvedPath,
            _ => new Lazy<Task<(RawCadGraph Raw, CadUnitAnalysisResult Units)>>(loader, LazyThreadSafetyMode.ExecutionAndPublication));
        try
        {
            return await lazy.Value.ConfigureAwait(false);
        }
        catch
        {
            // Do not cache failures or cancellations; a later caller may retry.
            _entries.TryRemove(new KeyValuePair<string, Lazy<Task<(RawCadGraph Raw, CadUnitAnalysisResult Units)>>>(resolvedPath, lazy));
            throw;
        }
    }
}
