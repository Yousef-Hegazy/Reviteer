using System.Text;
using Reviteer.Contracts;
using Reviteer.Ingestion.Features.AcadSharpImport;
using Reviteer.Ingestion.Features.Normalization;
using Xunit;

namespace Reviteer.Tests.Geometry;

public sealed class NormalizationTests
{
    [Theory]
    [InlineData(4, 1)]
    [InlineData(5, 10)]
    [InlineData(6, 1000)]
    public void UnitsConvertToMillimeters(int units, double scale)
    {
        var graph = new RawCadGraph { Entities = [new CadEntity("1", "A", "LINE", [new Point3(2, 3, 0)]) { RadiusMm = 2 }] };
        var result = CadNormalizer.Normalize(graph, units);
        Assert.Equal(new Point3(2 * scale, 3 * scale, 0), result.Graph.Entities[0].Points[0]);
        Assert.Equal(2 * scale, result.Graph.Entities[0].RadiusMm);
    }

    [Fact]
    public void RebaseIsReversibleAndLeavesBlockCoordinatesLocal()
    {
        var entity = new CadEntity("1", "A", "LINE", [new Point3(500000, 2700000, 4), new Point3(500002, 2700003, 4)]);
        var graph = new RawCadGraph { Entities = [entity], Blocks = [new CadBlock("B", [entity with { Points = [new Point3(1, 2, 0)] }], [])] };
        var result = CadNormalizer.Normalize(graph, 6);
        Assert.True(result.Transform.Rebased);
        Assert.Equal(new Point3(500000000, 2700000000, 0), result.Transform.OriginMm);
        Assert.Equal(new Point3(2000, 3000, 4000), result.Graph.Entities[0].Points[1]);
        Assert.Equal(new Point3(1000, 2000, 0), result.Graph.Blocks[0].Entities[0].Points[0]);
    }

    [Fact]
    public void CompensatingBlockInsertOffsetsAndEmptyInsertsDoNotTriggerFalseRebase()
    {
        var wallLine = new CadEntity("1", "WALLG", "LINE", [new Point3(2, 4, 0), new Point3(12, 4, 0)]);
        var colInsert = new CadEntity("2", "COL", "INSERT", [new Point3(-2642, -1182, 0)], BlockName: "col_gf");
        var emptyInsert = new CadEntity("3", "4", "INSERT", [new Point3(-2700, -1244, 0)], BlockName: "SPETIC");
        var colBlock = new CadBlock("col_gf", [
            new CadEntity("c1", "COL", "LWPOLYLINE", [new Point3(2645, 1188, 0), new Point3(2645.4, 1188, 0), new Point3(2645.4, 1188.2, 0), new Point3(2645, 1188.2, 0)]) { IsClosed = true }
        ], []);
        var emptyBlock = new CadBlock("SPETIC", [], []);
        var graph = new RawCadGraph
        {
            Entities = [wallLine, colInsert, emptyInsert],
            Blocks = [colBlock, emptyBlock]
        };

        var result = CadNormalizer.Normalize(graph, 6);

        Assert.False(result.Transform.Rebased);
        Assert.Equal(new Point3(0, 0, 0), result.Transform.OriginMm);
        Assert.Equal(new Point3(2000, 4000, 0), result.Graph.Entities[0].Points[0]);
        Assert.Equal(new Point3(12000, 4000, 0), result.Graph.Entities[0].Points[1]);
    }

    [Fact]
    public void UnitlessRequiresUnambiguousEvidence()
    {
        Assert.Equal(1000, CadNormalizer.Normalize(new RawCadGraph(), 0, [0.9]).Transform.MillimetersPerUnit);
        Assert.Throws<InvalidDataException>(() => CadNormalizer.Normalize(new RawCadGraph(), 0, [90]));
        Assert.Contains("conflicts", CadNormalizer.Normalize(new RawCadGraph(), 4, [0.9]).Transform.UnitEvidence);
    }

    [Fact]
    public void ArabicAndMixedTextAreNormalizedExplicitly()
    {
        Assert.Equal("Room مجلس 12", ArabicTextNormalizer.Normalize("Room ﺲﻠﺠﻣ 12", true));
        Assert.Equal("غرفة نوم", ArabicTextNormalizer.Decode(Encoding.UTF8.GetBytes("غرفة نوم"), false));
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var bytes = Encoding.GetEncoding(1256).GetBytes("صالة A1");
        Assert.Equal("صالة A1", ArabicTextNormalizer.Decode(bytes, true));
        Assert.Equal("غرفة نوم 1", ArabicTextNormalizer.Normalize("غرفة نوم 1"));
        Assert.Equal("مجلس 101", ArabicTextNormalizer.Normalize("ﺲﻠﺠﻣ 101", true));
        Assert.Equal("حمام / WC", ArabicTextNormalizer.Normalize("ﻡﺎﻤﺣ / WC", true));
    }

    [Fact]
    public async Task ImporterNormalizesTextAfterReadingDrawing()
    {
        var fixture = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Reviteer.Tests.Golden", "Fixtures", "ingestion.dxf"));
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.dxf");
        try
        {
            var source = await File.ReadAllTextAsync(fixture, TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(path, source.Replace("Hello", "ﻣﺠﻠﺲ 101", StringComparison.Ordinal), TestContext.Current.CancellationToken);
            var graph = await new AcadSharpIngestionProvider().ImportAsync(path, cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal("مجلس 101", Assert.Single(graph.Entities, e => e.Type == "TEXT").Text);

            var rawGraph = await new AcadSharpIngestionProvider().ImportAsync(path, unitlessMillimetersPerUnit: null, normalizeArabic: false, cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal("ﻣﺠﻠﺲ 101", Assert.Single(rawGraph.Entities, e => e.Type == "TEXT").Text);
        }
        finally { File.Delete(path); }
    }
}
