using Reviteer.Standards.Features.PdfOcrBenchmark;
using Xunit;

namespace Reviteer.Tests.Golden;

public sealed class PdfOcrAccuracyTests
{
    [Fact]
    public void ScoresEachScriptAgainstItsOwnReference()
    {
        Assert.Equal(0.75, TextAccuracy.English("Wall جدار", "Wal جدار"));
        Assert.Equal(1, TextAccuracy.Arabic("Wall جدار", "Wal جدار"));
        Assert.Null(TextAccuracy.Arabic("Wall", "Wall"));
    }
}
