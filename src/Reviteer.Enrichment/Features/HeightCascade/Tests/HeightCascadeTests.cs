#if HEIGHT_TESTS
using Reviteer.Contracts;
using Reviteer.Enrichment.Features.HeightCascade;
using Xunit;

namespace Reviteer.Enrichment.Features.HeightCascade.Tests;

public sealed class HeightCascadeTests
{
    private readonly HeightCascade cascade = new();
    private static readonly HeightLevelBinding Levels = new(new("L1", "Ground", 0), new("L2", "First", 3600));

    [Fact]
    public void ResolvesInOrderAndRetainsBinding()
    {
        Assert.Equal(new(2200, HeightSourceTier.Extracted, Levels), cascade.Resolve(new(2200, 2100, Levels)));
        Assert.Equal(new(2100, HeightSourceTier.ProfileDefault, Levels), cascade.Resolve(new(null, 2100, Levels)));
        Assert.Equal(new(3600, HeightSourceTier.LevelBinding, Levels), cascade.Resolve(new(null, null, Levels)));
        Assert.Equal(new(2200, HeightSourceTier.Extracted, null), cascade.Resolve(new(2200, null, null)));
    }

    [Fact]
    public void RejectsMissingOrInvalidSources()
    {
        Assert.Throws<InvalidOperationException>(() => cascade.Resolve(new(null, null, null)));
        Assert.Throws<ArgumentOutOfRangeException>(() => cascade.Resolve(new(double.NaN, null, null)));
        Assert.Throws<ArgumentOutOfRangeException>(() => cascade.Resolve(new(null, 0, null)));
        Assert.Throws<ArgumentException>(() => cascade.Resolve(new(null, null, new(Levels.Top, Levels.Base))));
    }

    [Theory]
    [InlineData("90x220", 2200)]
    [InlineData("90 × 215.5", 2155)]
    public void ParsesOpeningDimensions(string text, double expected) => Assert.Equal(expected, HeightAnnotationParser.ParseOpeningHeightMm(text));

    [Fact]
    public void ParsesDatumsAndSillWithoutCultureDependence()
    {
        Assert.Equal(3600, HeightAnnotationParser.ParseDatumElevationMm("+3.60"));
        Assert.Equal(-500, HeightAnnotationParser.ParseDatumElevationMm("-0.50"));
        Assert.Equal(900, HeightAnnotationParser.ParseSillHeightMm("SH:90"));
        Assert.Null(HeightAnnotationParser.ParseOpeningHeightMm("garbage 90x220"));
        Assert.Null(HeightAnnotationParser.ParseDatumElevationMm("3.60"));
    }
}
#endif
