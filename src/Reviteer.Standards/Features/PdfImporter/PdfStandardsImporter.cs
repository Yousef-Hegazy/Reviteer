using Reviteer.Standards.Features.PdfOcrBenchmark;

namespace Reviteer.Standards.Features.PdfImporter;

public enum PdfImportSource { Digital, LocalOcr, CloudOcr }

public sealed record PdfImportPage(int Number, PdfImportSource Source, string Text,
    IReadOnlyList<IReadOnlyList<string>> Rows, double? Confidence, string? Limitation);
public sealed record PdfImportResult(IReadOnlyList<PdfImportPage> Pages, int? CloudChecksRemaining = null);
public sealed record CloudOcrPageResult(string Text, int? RemainingChecks = null);
public sealed record PdfImportOptions(bool CloudConsent = false, double MinimumConfidence = 0.8, IReadOnlySet<int>? CloudPages = null);

/// <summary>The implementation must call the authenticated Reviteer HTTPS proxy, never an OCR provider directly.</summary>
public interface ICloudOcrProxy
{
    bool IsAvailable => true;
    Task<CloudOcrPageResult> RecognizePageAsync(byte[] png, string jobId, int pageCount, int pageNumber, CancellationToken cancellationToken);
    Task CloseAsync(string jobId, CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>Extracts local digital text first, then offline OCR; cloud access requires explicit consent.</summary>
public sealed class PdfStandardsImporter(IBenchmarkOcr localOcr, ICloudOcrProxy? cloudProxy = null)
{
    public bool IsCloudOcrAvailable => cloudProxy?.IsAvailable == true;

    public Task<PdfImportResult> ImportAsync(string path, PdfImportOptions? options = null,
        CancellationToken cancellationToken = default) =>
        ImportAsync(path, options, null, cancellationToken);

    public async Task<PdfImportResult> ImportAsync(string path, PdfImportOptions? options,
        Action<int, int>? reportProgress, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("A PDF standards document is required.", nameof(path));
        options ??= new PdfImportOptions();
        if (!double.IsFinite(options.MinimumConfidence) || options.MinimumConfidence is < 0 or > 1)
            throw new ArgumentOutOfRangeException(nameof(options));

        var pageCount = await PdfTextExtractor.GetPageCountAsync(path, cancellationToken).ConfigureAwait(false);
        reportProgress?.Invoke(0, pageCount);
        var pages = new List<PdfImportPage>(pageCount);
        int? remaining = null;
        string? cloudJobId = null;
        try
        {
            await foreach (var page in PdfTextExtractor.StreamPagesAsync(path, cancellationToken).ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!string.IsNullOrWhiteSpace(page.Text))
                {
                    pages.Add(new(page.Number, PdfImportSource.Digital, page.Text, page.Rows, null, null));
                    reportProgress?.Invoke(pages.Count, pageCount);
                    continue;
                }

                var texts = new List<OcrText>();
                string? limitation = page.Images.Count == 0 || page.UndecodableImages > 0
                    ? "Page rendering unavailable or images could not be decoded; OCR may be incomplete." : null;
                if (page.Images.Count > 1) limitation = "OCR used separate images without reconstructing page layout.";
                try
                {
                    foreach (var image in page.Images)
                        texts.Add(await localOcr.RecognizeAsync(image, cancellationToken).ConfigureAwait(false));
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    limitation = "Local OCR failed; the page requires review.";
                }
                var text = string.Join('\n', texts.Select(item => item.Text));
                var scored = texts.Where(item => item.Confidence.HasValue).ToArray();
                double? confidence = scored.Length == 0 ? null : scored.Average(item => item.Confidence!.Value);
                var degraded = string.IsNullOrWhiteSpace(text) || limitation is not null ||
                    confidence is null || confidence < options.MinimumConfidence;
                var source = PdfImportSource.LocalOcr;
                if (degraded && options.CloudConsent && options.CloudPages?.Contains(page.Number) == true && cloudProxy?.IsAvailable == true &&
                    page.Images.Count == 1 && page.UndecodableImages == 0)
                {
                    cloudJobId ??= Guid.NewGuid().ToString("D");
                    var cloud = await cloudProxy.RecognizePageAsync(
                        page.Images[0], cloudJobId, options.CloudPages!.Count, page.Number, cancellationToken).ConfigureAwait(false);
                    text = cloud.Text;
                    confidence = null;
                    remaining = cloud.RemainingChecks;
                    source = PdfImportSource.CloudOcr;
                    limitation = string.IsNullOrWhiteSpace(text) ? "Cloud OCR returned no text; the page requires review." : null;
                }
                else if (degraded && limitation is null) limitation = "Local OCR confidence is below the threshold; the page requires review.";
                pages.Add(new(page.Number, source, text, page.Rows, confidence, limitation));
                reportProgress?.Invoke(pages.Count, pageCount);
            }
            return new(pages, remaining);
        }
        finally
        {
            if (cloudJobId is not null && cloudProxy is not null)
            {
                using var closeTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                try { await cloudProxy.CloseAsync(cloudJobId, closeTimeout.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (closeTimeout.IsCancellationRequested) { /* Reservation expires server-side. */ }
            }
        }
    }
}
