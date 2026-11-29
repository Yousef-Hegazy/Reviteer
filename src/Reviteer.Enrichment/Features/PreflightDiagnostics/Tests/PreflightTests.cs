#if PREFLIGHT_TESTS
using Reviteer.Contracts;
using Reviteer.Enrichment.Features.DeterministicMapping;
using Reviteer.Enrichment.Features.PreflightDiagnostics;
using Xunit;

namespace Reviteer.Enrichment.Features.PreflightDiagnostics.Tests;

public sealed class PreflightTests
{
    [Fact]
    public async Task ClassifiesMappedAndProblemElementsAndPreservesSuggestions()
    {
        var engine = new PreflightDiagnosticsEngine();
        var suggestion = new SuggestedRemapping("Walls", "200mm wall");
        var results = await engine.DiagnoseAsync([
            Element("green", new("A", "Walls", "Wall", false, false)),
            Element("unmapped", new("A", "Unmapped", "Default", true, true), [suggestion]),
            Element("fallback", new("A", "Walls", "Default", false, true)),
            new(new CadEntity("ambiguous", "A", "Line", []), new("A", "Walls", "Wall", false, false), [suggestion], true, true)
        ]);
        Assert.Equal(PreflightSeverity.Green, results[0].Severity);
        Assert.Equal(PreflightReasonCodes.Ready, results[0].ReasonCode);
        Assert.Equal(new[] { "UNMAPPED_LAYER", "FALLBACK_FAMILY", "AMBIGUOUS_MAPPING", "DEVIATION" }, results.Skip(1).Select(x => x.ReasonCode));
        Assert.All(results.Skip(1), x => Assert.Equal(PreflightSeverity.Amber, x.Severity));
        Assert.Equal("unmapped", results[1].ElementId);
        Assert.Equal(suggestion, Assert.Single(results[1].SuggestedRemappings));
        Assert.Equal("ambiguous", results[4].ElementId);
    }

    [Fact]
    public async Task RejectsMismatchedMappingsAndHonorsCancellation()
    {
        var engine = new PreflightDiagnosticsEngine();
        await Assert.ThrowsAsync<ArgumentException>(() => engine.DiagnoseAsync([Element("id", new("B", "Walls", "Wall", false, false))]));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => engine.DiagnoseAsync([], cancellation.Token));
    }

    private static PreflightElement Element(string id, LayerMappingResult mapping, IReadOnlyList<SuggestedRemapping>? suggestions = null) =>
        new(new CadEntity(id, "A", "Line", []), mapping, suggestions);
}
#endif
