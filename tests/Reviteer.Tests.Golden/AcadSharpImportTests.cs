using ACadSharp.IO;
using Reviteer.Ingestion.Features.AcadSharpImport;
using Xunit;

namespace Reviteer.Tests.Golden;

public sealed class AcadSharpImportTests
{
    private static string Fixture => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "Fixtures", "ingestion.dxf"));

    [Fact]
    public async Task Dxf_ExtractsGeometryTextAndXrefDeterministically()
    {
        var importer = new AcadSharpIngestionProvider();
        var graph = await importer.ImportAsync(Fixture, cancellationToken: TestContext.Current.CancellationToken);
        var again = await importer.ImportAsync(Fixture, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(graph), System.Text.Json.JsonSerializer.Serialize(again));
        Assert.Contains(graph.Layers, l => l.Name == "WALLS" && l.ColorIndex == 3);
        Assert.Equal(new(1, 2, 0), Assert.Single(graph.Entities, e => e.Type == "LINE").Points[0]);
        Assert.Equal(5, Assert.Single(graph.Entities, e => e.Type == "CIRCLE").RadiusMm);
        var arc = Assert.Single(graph.Entities, e => e.Type == "ARC");
        Assert.Equal(45, arc.StartAngleDeg!.Value, 8);
        Assert.Equal(90, arc.EndAngleDeg!.Value, 8);
        var polyline = Assert.Single(graph.Entities, e => e.Type == "LWPOLYLINE");
        Assert.True(polyline.IsClosed);
        Assert.Equal([0.5, 0], polyline.VertexBulges);
        Assert.Equal("Hello", Assert.Single(graph.Entities, e => e.Type == "TEXT").Text);
        Assert.Equal("World", Assert.Single(graph.Entities, e => e.Type == "MTEXT").Text);
        var insert = Assert.Single(graph.Entities, e => e.Type == "INSERT");
        Assert.Equal("xref-plan", insert.BlockName);
        Assert.Equal(@"..\refs\plan.dwg", insert.XrefPath);
        Assert.Equal(new(2, 3, 1), insert.Scale);
        Assert.Equal(30, insert.RotationDeg!.Value, 8);
        Assert.Equal(insert.XrefPath, Assert.Single(graph.Blocks, b => b.Name == "xref-plan").XrefPath);
    }

    [Fact]
    public async Task InsertAttributesAreAssociatedWithTheirInsert()
    {
        var path = Path.Combine(Path.GetDirectoryName(Fixture)!, "insert.dxf");
        var graph = await new AcadSharpIngestionProvider().ImportAsync(path, 1, TestContext.Current.CancellationToken);
        var insert = Assert.Single(graph.Entities, e => e.Type == "INSERT");
        Assert.Contains(insert.Attributes!, a => a.Tag == "TAG" && a.Value == "Value");
    }

    [Fact]
    public async Task ConvertsInchesToMillimeters()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.dxf");
        try
        {
            var source = await File.ReadAllTextAsync(Fixture, TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(path, source.Replace("$INSUNITS\n70\n4", "$INSUNITS\n70\n1", StringComparison.Ordinal).Replace("$INSUNITS\r\n70\r\n4", "$INSUNITS\r\n70\r\n1", StringComparison.Ordinal), TestContext.Current.CancellationToken);
            var graph = await new AcadSharpIngestionProvider().ImportAsync(path, cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal(25.4, Assert.Single(graph.Entities, e => e.Type == "LINE").Points[0].X, 8);
            Assert.Equal(127, Assert.Single(graph.Entities, e => e.Type == "CIRCLE").RadiusMm);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task SplinesAndEllipsesAreTessellatedAndUnsupportedEntitiesAreCounted()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.dxf");
        try
        {
            var document = new ACadSharp.CadDocument();
            document.Header.InsUnits = ACadSharp.Types.Units.UnitsType.Millimeters;
            var ellipse = new ACadSharp.Entities.Ellipse { Center = new(0, 0, 0), MajorAxisEndPoint = new(10, 0, 0), RadiusRatio = 0.5 };
            var spline = new ACadSharp.Entities.Spline { Degree = 3 };
            spline.ControlPoints.AddRange([new(0, 0, 0), new(5, 10, 0), new(10, -10, 0), new(15, 0, 0)]);
            spline.Knots.AddRange([0, 0, 0, 0, 1, 1, 1, 1]);
            document.Entities.Add(ellipse);
            document.Entities.Add(spline);
            document.Entities.Add(new ACadSharp.Entities.Hatch());
            using (var writer = new DxfWriter(path, document, false)) writer.Write();
            var graph = await new AcadSharpIngestionProvider().ImportAsync(path, 1, TestContext.Current.CancellationToken);
            Assert.Equal(2, graph.Entities.Count(e => e.Type == "LWPOLYLINE" && e.Points.Count > 2));
            var diagnostic = Assert.Single(graph.Diagnostics);
            Assert.Equal("HATCH", diagnostic.EntityType);
            Assert.Equal(1, diagnostic.Count);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task OversizedFilesAndEntityCountsFailWithClearErrors()
    {
        var path = Path.Combine(Path.GetDirectoryName(Fixture)!, "ingestion.dxf");
        var tiny = new AcadSharpIngestionProvider(new CadImportLimits(10, 1000, 1000));
        var size = await Assert.ThrowsAsync<InvalidDataException>(() => tiny.ImportAsync(path, 1, TestContext.Current.CancellationToken));
        Assert.Contains("MB", size.Message);
        var few = new AcadSharpIngestionProvider(new CadImportLimits(long.MaxValue, 1, 1000));
        var count = await Assert.ThrowsAsync<InvalidDataException>(() => few.ImportAsync(path, 1, TestContext.Current.CancellationToken));
        Assert.Contains("entities", count.Message);
    }

    [Fact]
    public async Task UnreadableFileSurfacesAsDwgParseException()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.dwg");
        try
        {
            await File.WriteAllBytesAsync(path, new byte[64], TestContext.Current.CancellationToken);
            await Assert.ThrowsAsync<DwgParseException>(() => new AcadSharpIngestionProvider().ImportAsync(path, 1, TestContext.Current.CancellationToken));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task Dwg_ExtractsSamePrimitives()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.dwg");
        try
        {
            var document = new ACadSharp.CadDocument();

            document.Entities.Add(new ACadSharp.Entities.Line());
            using (var writer = new DwgWriter(path, document)) writer.Write();
            var graph = await new AcadSharpIngestionProvider().ImportAsync(path, 1, TestContext.Current.CancellationToken);
            Assert.Contains(graph.Entities, e => e.Type == "LINE");
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task CancelledRequest_DoesNotOpenFile()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new AcadSharpIngestionProvider().ImportAsync("missing.dxf", cancellationToken: cancellation.Token));
    }
}
