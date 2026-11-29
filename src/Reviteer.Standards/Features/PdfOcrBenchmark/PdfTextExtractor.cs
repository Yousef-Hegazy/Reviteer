using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace Reviteer.Standards.Features.PdfOcrBenchmark;

public sealed record PdfExtractedPage(int Number, string Text, IReadOnlyList<IReadOnlyList<string>> Rows, IReadOnlyList<byte[]> Images, int UndecodableImages);

/// <summary>Extracts digital text, positioned rows and embedded images on a worker thread.</summary>
public static class PdfTextExtractor
{
    public static Task<IReadOnlyList<PdfExtractedPage>> ExtractAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return Task.Run<IReadOnlyList<PdfExtractedPage>>(() =>
        {
            using var document = PdfDocument.Open(path);
            var pages = new List<PdfExtractedPage>(document.NumberOfPages);
            foreach (var page in document.GetPages())
            {
                cancellationToken.ThrowIfCancellationRequested();
                var words = page.GetWords().OrderByDescending(word => word.BoundingBox.Bottom).ToArray();
                var lines = new List<List<UglyToad.PdfPig.Content.Word>>();
                foreach (var word in words)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var line = lines.Find(row => Math.Abs(row[0].BoundingBox.Bottom - word.BoundingBox.Bottom) <= 2);
                    if (line is null) { line = []; lines.Add(line); }
                    line.Add(word);
                }
                var rows = lines.Select(row => (IReadOnlyList<string>)row.OrderBy(word => word.BoundingBox.Left).Select(word => word.Text).ToArray()).ToArray();
                var images = new List<byte[]>();
                var undecodable = 0;
                foreach (var image in page.GetImages())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (image.TryGetPng(out var png)) images.Add(png);
                    else undecodable++;
                }
                pages.Add(new PdfExtractedPage(page.Number, ContentOrderTextExtractor.GetText(page), rows, images, undecodable));
            }
            return pages;
        }, cancellationToken);
    }
}
