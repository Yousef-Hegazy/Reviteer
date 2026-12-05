using Reviteer.Standards.Features.PdfImporter;
using Reviteer.Standards.Features.PdfOcrBenchmark;
using SkiaSharp;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;
using Xunit;

namespace Reviteer.Tests.Golden;

public sealed class PdfStandardsImporterTests
{
    [Fact]
    public async Task DigitalTextNeverCallsOcrOrCloud()
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        builder.AddPage(300, 300).AddText("WALL 200", 12, new PdfPoint(20, 250), font);
        var proxy = new Proxy();
        await WithPdf(builder.Build(), async path =>
        {
            var result = await new PdfStandardsImporter(new Ocr(), proxy).ImportAsync(path, new(true));
            Assert.Equal(PdfImportSource.Digital, Assert.Single(result.Pages).Source);
            Assert.Equal(0, proxy.Calls);
        });
    }

    [Theory]
    [InlineData(false, 1, 0.2, PdfImportSource.LocalOcr, 0)]
    [InlineData(true, 1, 0.9, PdfImportSource.LocalOcr, 0)]
    [InlineData(true, 2, 0.2, PdfImportSource.LocalOcr, 0)]
    [InlineData(true, 1, 0.2, PdfImportSource.CloudOcr, 1)]
    public async Task CloudRequiresConsentAndDegradedLocalOutput(bool consent, int selectedPage, double confidence, PdfImportSource source, int calls)
    {
        using var bitmap = new SKBitmap(20, 20);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        var builder = new PdfDocumentBuilder();
        builder.AddPage(300, 300).AddPng(data.ToArray(), new PdfRectangle(0, 0, 200, 200));
        var proxy = new Proxy();
        await WithPdf(builder.Build(), async path =>
        {
            var result = await new PdfStandardsImporter(new Ocr(confidence), proxy).ImportAsync(path, new(consent, CloudPages: new HashSet<int> { selectedPage }));
            Assert.Equal(source, Assert.Single(result.Pages).Source);
            Assert.Equal(calls, proxy.Calls);
        });
    }

    [Fact]
    public void TokenProtectionUsesCurrentUserDpapi()
    {
        if (!OperatingSystem.IsWindows()) return;
        var encrypted = OcrSessionTokenProtection.Protect("session-token");
        Assert.NotEqual(System.Text.Encoding.UTF8.GetBytes("session-token"), encrypted);
        Assert.Equal("session-token", OcrSessionTokenProtection.Unprotect(encrypted));
    }

    private static async Task WithPdf(byte[] bytes, Func<string, Task> action)
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.pdf");
        try { await File.WriteAllBytesAsync(path, bytes); await action(path); }
        finally { File.Delete(path); }
    }

    private sealed class Ocr(double confidence = 0.9) : IBenchmarkOcr
    {
        public string OcrModelProfile => "test";
        public bool SupportsArabic => true;
        public Task<OcrText> RecognizeAsync(byte[] png, CancellationToken cancellationToken) => Task.FromResult(new OcrText("local", confidence));
    }

    private sealed class Proxy : ICloudOcrProxy
    {
        public int Calls { get; private set; }
        public Task<CloudOcrPageResult> RecognizePageAsync(byte[] png, string jobId, int pageCount, int pageNumber, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new CloudOcrPageResult("cloud"));
        }
    }
}
