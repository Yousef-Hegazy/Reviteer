using Reviteer.Standards.Features.PdfOcrBenchmark;
using SkiaSharp;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;
using Xunit;

namespace Reviteer.Tests.Golden;

public sealed class PdfOcrBenchmarkTests
{
    [Fact]
    public async Task RapidOcrRunsOnEmbeddedImage()
    {
        using var bitmap = new SKBitmap(100, 100);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        var packages = Environment.GetEnvironmentVariable("NUGET_PACKAGES") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
        var modelDir = Path.Combine(packages, "rapidocrnet", "4.2.0", "models", "v5");
        var models = new OcrModelPaths(Path.Combine(modelDir, "ch_PP-OCRv5_mobile_det.onnx"),
            Path.Combine(modelDir, "ch_PP-LCNet_x0_25_textline_ori_cls_mobile.onnx"),
            Path.Combine(modelDir, "latin_PP-OCRv5_rec_mobile_infer.onnx"), Path.Combine(modelDir, "ppocrv5_latin_dict.txt"), "PP-OCRv5 Latin", false);
        var result = await new RapidOcrBenchmark(models).RecognizeAsync(data.ToArray(), TestContext.Current.CancellationToken);
        Assert.True(string.IsNullOrWhiteSpace(result.Text));
    }

    [Fact]
    public async Task DigitalPdfProducesDeterministicTextAndRows()
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        var page = builder.AddPage(300, 300);
        page.AddText("WALL", 12, new PdfPoint(20, 250), font);
        page.AddText("200", 12, new PdfPoint(120, 250), font);
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.pdf");
        try
        {
            await File.WriteAllBytesAsync(path, builder.Build(), TestContext.Current.CancellationToken);
            var benchmark = new PdfOcrBenchmark(new UnexpectedOcr());
            var references = new Dictionary<int, string> { [1] = "WALL 200" };
            var first = await benchmark.RunAsync(path, references, TestContext.Current.CancellationToken);
            var second = await benchmark.RunAsync(path, references, TestContext.Current.CancellationToken);
            var result = Assert.Single(first.Pages);
            Assert.Equal("digital", result.Source);
            Assert.Contains("WALL", result.Text, StringComparison.Ordinal);
            Assert.Equal(new[] { "WALL", "200" }, Assert.Single(result.Rows));
            Assert.Equal(1, result.EnglishAccuracy);
            Assert.Null(result.ArabicAccuracy);
            Assert.Equal(result.Text, Assert.Single(second.Pages).Text);
            Assert.Equal(result.Rows.SelectMany(row => row), second.Pages.Single().Rows.SelectMany(row => row));
            Assert.True(first.Elapsed >= TimeSpan.Zero);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task StreamsPagesOneAtATimeAndBucketsRowsByBottom()
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        for (var i = 1; i <= 3; i++)
        {
            var page = builder.AddPage(300, 300);
            page.AddText($"P{i}", 12, new PdfPoint(120, 250.4), font);
            page.AddText("A", 12, new PdfPoint(20, 250), font);
            page.AddText("LOW", 12, new PdfPoint(20, 100), font);
        }
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.pdf");
        try
        {
            var token = TestContext.Current.CancellationToken;
            await File.WriteAllBytesAsync(path, builder.Build(), token);
            Assert.Equal(3, await PdfTextExtractor.GetPageCountAsync(path, token));
            var numbers = new List<int>();
            await foreach (var page in PdfTextExtractor.StreamPagesAsync(path, token))
            {
                numbers.Add(page.Number);
                Assert.Equal(2, page.Rows.Count);
                Assert.Equal(["A", $"P{page.Number}"], page.Rows[0]);
                Assert.Equal(["LOW"], page.Rows[1]);
                if (numbers.Count == 2) break; // early exit must not hang or leak the producer
            }
            Assert.Equal([1, 2], numbers);
            Assert.Equal(3, (await PdfTextExtractor.ExtractAsync(path, token)).Count);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task EmbeddedScanUsesOcrAndScoresReference()
    {
        using var bitmap = new SKBitmap(20, 20);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        var builder = new PdfDocumentBuilder();
        builder.AddPage(300, 300).AddPng(data.ToArray(), new PdfRectangle(0, 0, 200, 200));
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.pdf");
        try
        {
            await File.WriteAllBytesAsync(path, builder.Build(), TestContext.Current.CancellationToken);
            var result = await new PdfOcrBenchmark(new SampleOcr()).RunAsync(path,
                new Dictionary<int, string> { [1] = "Wall جدار" }, TestContext.Current.CancellationToken);
            var page = Assert.Single(result.Pages);
            Assert.Equal("ocr", page.Source);
            Assert.Equal("Wall جدار", page.Text);
            Assert.Equal(0.9, page.Confidence);
            Assert.Equal(1, page.ArabicAccuracy);
            Assert.Null(page.Limitation);
            Assert.Equal("test Arabic", result.OcrModelProfile);
            Assert.True(result.SupportsArabic);
            Assert.Equal(0, result.UnsupportedOrUndecodableImageCount);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task BlankPageReportsMissingRenderableImage()
    {
        var builder = new PdfDocumentBuilder();
        builder.AddPage(300, 300);
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.pdf");
        try
        {
            await File.WriteAllBytesAsync(path, builder.Build(), TestContext.Current.CancellationToken);
            var result = await new PdfOcrBenchmark(new UnexpectedOcr()).RunAsync(path, new Dictionary<int, string>(), TestContext.Current.CancellationToken);
            Assert.NotNull(Assert.Single(result.Pages).Limitation);
        }
        finally { File.Delete(path); }
    }

    private sealed class UnexpectedOcr : IBenchmarkOcr
    {
        public string OcrModelProfile => "unused";
        public bool SupportsArabic => false;
        public Task<OcrText> RecognizeAsync(byte[] png, CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected OCR");
    }

    private sealed class SampleOcr : IBenchmarkOcr
    {
        public string OcrModelProfile => "test Arabic";
        public bool SupportsArabic => true;
        public Task<OcrText> RecognizeAsync(byte[] png, CancellationToken cancellationToken) => Task.FromResult(new OcrText("Wall جدار", 0.9));
    }
}
