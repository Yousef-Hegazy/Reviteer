using System.Runtime.CompilerServices;
using System.Threading.Channels;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace Reviteer.Standards.Features.PdfOcrBenchmark;

public sealed record PdfExtractedPage(int Number, string Text, IReadOnlyList<IReadOnlyList<string>> Rows, IReadOnlyList<byte[]> Images, int UndecodableImages);

/// <summary>Extracts digital text, positioned rows and embedded images on a worker thread, one page at a time.</summary>
public static class PdfTextExtractor
{
    private const double RowBucketPoints = 2.0;

    public static Task<int> GetPageCountAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return Task.Run(() =>
        {
            using var document = PdfDocument.Open(path);
            return document.NumberOfPages;
        }, cancellationToken);
    }

    /// <summary>
    /// Streams pages with backpressure (at most one page buffered) so page images are never all resident at once.
    /// </summary>
    public static async IAsyncEnumerable<PdfExtractedPage> StreamPagesAsync(
        string path,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var channel = Channel.CreateBounded<PdfExtractedPage>(new BoundedChannelOptions(1)
        {
            SingleReader = true,
            SingleWriter = true,
            FullMode = BoundedChannelFullMode.Wait
        });
        var token = linked.Token;
        var producer = Task.Run(async () =>
        {
            try
            {
                using var document = PdfDocument.Open(path);
                foreach (var page in document.GetPages())
                {
                    token.ThrowIfCancellationRequested();
                    await channel.Writer.WriteAsync(ExtractPage(page, token), token).ConfigureAwait(false);
                }
                channel.Writer.TryComplete();
            }
            catch (Exception ex)
            {
                channel.Writer.TryComplete(ex);
            }
        }, CancellationToken.None);

        try
        {
            await foreach (var page in channel.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
                yield return page;
        }
        finally
        {
            await linked.CancelAsync().ConfigureAwait(false);
            await producer.ConfigureAwait(false);
        }
    }

    /// <summary>Materializes every page; prefer <see cref="StreamPagesAsync"/> for large documents.</summary>
    public static async Task<IReadOnlyList<PdfExtractedPage>> ExtractAsync(string path, CancellationToken cancellationToken = default)
    {
        var pages = new List<PdfExtractedPage>();
        await foreach (var page in StreamPagesAsync(path, cancellationToken).ConfigureAwait(false)) pages.Add(page);
        return pages;
    }

    private static PdfExtractedPage ExtractPage(UglyToad.PdfPig.Content.Page page, CancellationToken cancellationToken)
    {
        // Bucket words by rounded Bottom: O(n) instead of scanning every existing row per word.
        var buckets = new SortedDictionary<long, List<UglyToad.PdfPig.Content.Word>>(Comparer<long>.Create((a, b) => b.CompareTo(a)));
        foreach (var word in page.GetWords())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var key = (long)Math.Round(word.BoundingBox.Bottom / RowBucketPoints, MidpointRounding.AwayFromZero);
            if (!buckets.TryGetValue(key, out var line)) buckets[key] = line = [];
            line.Add(word);
        }
        var rows = buckets.Values
            .Select(row => (IReadOnlyList<string>)row.OrderBy(word => word.BoundingBox.Left).Select(word => word.Text).ToArray())
            .ToArray();
        var images = new List<byte[]>();
        var undecodable = 0;
        foreach (var image in page.GetImages())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (image.TryGetPng(out var png)) images.Add(png);
            else undecodable++;
        }
        return new PdfExtractedPage(page.Number, ContentOrderTextExtractor.GetText(page), rows, images, undecodable);
    }
}
