using System.Diagnostics;
using RapidOcrNet;
using SkiaSharp;

namespace Reviteer.Standards.Features.PdfOcrBenchmark;

public sealed record OcrModelPaths(string Detection, string Classification, string Recognition, string Dictionary, string OcrModelProfile, bool SupportsArabic);
public sealed record OcrText(string Text, double? Confidence);
public sealed record BenchmarkPage(int Number, string Source, string Text, IReadOnlyList<IReadOnlyList<string>> Rows, double? Confidence, double? EnglishAccuracy, double? ArabicAccuracy, string? Limitation, int UnsupportedOrUndecodableImageCount);
public sealed record BenchmarkResult(IReadOnlyList<BenchmarkPage> Pages, TimeSpan Elapsed, int UnsupportedOrUndecodableImageCount, string OcrModelProfile, bool SupportsArabic);

public interface IBenchmarkOcr
{
    string OcrModelProfile { get; }
    bool SupportsArabic { get; }
    Task<OcrText> RecognizeAsync(byte[] png, CancellationToken cancellationToken);
}

/// <summary>OCR uses the explicitly supplied matching model and dictionary files.</summary>
public sealed class RapidOcrBenchmark(OcrModelPaths models) : IBenchmarkOcr
{
    public string OcrModelProfile => models.OcrModelProfile;
    public bool SupportsArabic => models.SupportsArabic;
    public Task<OcrText> RecognizeAsync(byte[] png, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var bitmap = SKBitmap.Decode(png) ?? throw new InvalidDataException("Unable to decode embedded PNG.");
        using var ocr = new RapidOcr();
        ArgumentNullException.ThrowIfNull(models);
        ocr.InitModels(models.Detection, models.Classification, models.Recognition, models.Dictionary);
        cancellationToken.ThrowIfCancellationRequested();
        var result = await ocr.DetectAsync(bitmap, RapidOcrOptions.Default, cancellationToken: cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        var scores = result.TextBlocks.SelectMany(block => block.CharScores ?? []).ToArray();
        return new OcrText(result.StrRes, scores.Length == 0 ? null : scores.Average());
    }, cancellationToken);
}

public sealed class PdfOcrBenchmark(IBenchmarkOcr ocr)
{
    public async Task<BenchmarkResult> RunAsync(string path, IReadOnlyDictionary<int, string> references, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(references);
        var watch = Stopwatch.StartNew();
        var input = await PdfTextExtractor.ExtractAsync(path, cancellationToken).ConfigureAwait(false);
        var pages = new List<BenchmarkPage>(input.Count);
        foreach (var page in input)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var text = page.Text;
            var source = "digital";
            double? confidence = null;
            string? limitation = null;
            if (string.IsNullOrWhiteSpace(text))
            {
                source = "ocr";
                var results = new List<OcrText>();
                foreach (var image in page.Images) results.Add(await ocr.RecognizeAsync(image, cancellationToken).ConfigureAwait(false));
                text = string.Join('\n', results.Select(result => result.Text));
                var scored = results.Where(result => result.Confidence.HasValue).ToArray();
                confidence = scored.Length == 0 ? null : scored.Average(result => result.Confidence!.Value);
                if (page.Images.Count == 0 || page.UndecodableImages > 0)
                    limitation = "Page rendering unavailable or embedded images could not be decoded; OCR may be incomplete.";
                else if (page.Images.Count > 1)
                    limitation = "OCR used separate embedded images without reconstructing the page layout.";
            }
            references.TryGetValue(page.Number, out var reference);
            pages.Add(new BenchmarkPage(page.Number, source, text, page.Rows, confidence,
                reference is null ? null : TextAccuracy.English(reference, text),
                reference is null ? null : TextAccuracy.Arabic(reference, text), limitation, page.UndecodableImages));
        }
        watch.Stop();
        return new BenchmarkResult(pages, watch.Elapsed, pages.Sum(page => page.UnsupportedOrUndecodableImageCount), ocr.OcrModelProfile, ocr.SupportsArabic);
    }
}
