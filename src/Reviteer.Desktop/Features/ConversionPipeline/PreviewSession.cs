using Reviteer.Contracts;

namespace Reviteer.Desktop.Features.ConversionPipeline;

public sealed record CachedSerializedPreview(
    long Revision,
    string Json,
    IReadOnlyList<string> Layers,
    string? LevelName,
    int MaxChunkChars,
    IReadOnlyList<(int Start, int Length)> ChunkRanges);

public sealed class PreviewSession(ConversionPipelineFacade pipeline)
{
    private readonly object gate = new();
    private long generation;
    private long validationTicket;
    private CancellationTokenSource? activeCts;
    private CancellationTokenSource? activePreviewReadCts;
    private ConversionPreview? current;
    private ConversionRequest? activeRequest;
    private CachedSerializedPreview? cachedPreview;

    public ConversionRequest ActiveRequest
    {
        get { lock (gate) return activeRequest ?? throw new InvalidOperationException("Validate a conversion first."); }
    }

    public ConversionPreview? Current
    {
        get { lock (gate) return current; }
    }

    public long CurrentRevision
    {
        get { lock (gate) return generation; }
    }

    public (ConversionRequest Request, ConversionPreview? Preview, long Generation) CaptureActive()
    {
        lock (gate)
        {
            var request = activeRequest ?? throw new InvalidOperationException("Validate a conversion first.");
            return (request, current, generation);
        }
    }

    /// <summary>
    /// The output path is a build parameter, not a conversion input: re-point the active request without
    /// invalidating the preview (generation, fingerprint and guided answers stay valid). Returns the request
    /// that was active before, or null when nothing is validated.
    /// </summary>
    public ConversionRequest? TryRetargetOutput(string outputPath)
    {
        lock (gate)
        {
            if (activeRequest is not { } previous) return null;
            activeRequest = previous with { OutputPath = outputPath };
            return previous;
        }
    }

    public bool IsGenerationCurrent(long expectedGeneration)
    {
        lock (gate) return generation == expectedGeneration;
    }

    public long ReserveValidationTicket()
    {
        CancellationTokenSource? ctsToCancel;
        CancellationTokenSource? previewCtsToCancel;
        long ticket;
        lock (gate)
        {
            ticket = ++validationTicket;
            ctsToCancel = activeCts;
            previewCtsToCancel = activePreviewReadCts;
        }
        TryCancel(ctsToCancel);
        TryCancel(previewCtsToCancel);
        return ticket;
    }

    public bool IsValidationTicketCurrent(long ticket)
    {
        lock (gate) return validationTicket == ticket;
    }

    public string? Invalidate()
    {
        CancellationTokenSource? ctsToCancel;
        CancellationTokenSource? previewCtsToCancel;
        string? previousOutput;
        lock (gate)
        {
            validationTicket++;
            generation++;
            previousOutput = activeRequest?.OutputPath;
            activeRequest = null;
            current = null;
            cachedPreview = null;
            ctsToCancel = activeCts;
            activeCts = null;
            previewCtsToCancel = activePreviewReadCts;
            activePreviewReadCts = null;
        }
        TryCancel(ctsToCancel);
        TryCancel(previewCtsToCancel);
        return previousOutput;
    }

    public void CancelPreviewRead(long? expectedRevision = null)
    {
        CancellationTokenSource? previewCtsToCancel = null;
        lock (gate)
        {
            if (!expectedRevision.HasValue || generation == expectedRevision.Value)
            {
                previewCtsToCancel = activePreviewReadCts;
                activePreviewReadCts = null;
            }
        }
        TryCancel(previewCtsToCancel);
    }

    public bool TryBeginPreviewRead(
        long? expectedRevision,
        CancellationToken callerToken,
        out ConversionPreview? preview,
        out long revision,
        out CachedSerializedPreview? cached,
        out CancellationTokenSource? linkedCts)
    {
        CancellationTokenSource? previousPreviewCts = null;
        try
        {
            lock (gate)
            {
                revision = generation;
                if (current is null || (expectedRevision.HasValue && expectedRevision.Value != revision))
                {
                    preview = null;
                    cached = null;
                    linkedCts = null;
                    return false;
                }

                preview = current;
                cached = cachedPreview is not null && cachedPreview.Revision == revision ? cachedPreview : null;
                if (cached is null)
                {
                    previousPreviewCts = activePreviewReadCts;
                    linkedCts = CancellationTokenSource.CreateLinkedTokenSource(callerToken);
                    activePreviewReadCts = linkedCts;
                }
                else
                {
                    linkedCts = null;
                }
                return true;
            }
        }
        finally
        {
            TryCancel(previousPreviewCts);
        }
    }

    public void EndPreviewRead(CancellationTokenSource? linkedCts)
    {
        if (linkedCts is null) return;
        lock (gate)
        {
            if (ReferenceEquals(activePreviewReadCts, linkedCts))
            {
                activePreviewReadCts = null;
            }
        }
        linkedCts.Dispose();
    }

    public void StoreCachedPreview(CachedSerializedPreview cached)
    {
        lock (gate)
        {
            if (generation == cached.Revision && current is not null)
            {
                cachedPreview = cached;
            }
        }
    }

    public CachedSerializedPreview? GetCachedPreview(long expectedRevision)
    {
        lock (gate)
        {
            return generation == expectedRevision && cachedPreview is not null && cachedPreview.Revision == expectedRevision
                ? cachedPreview
                : null;
        }
    }

    public Task<ConversionPreview> ValidateAsync(ConversionRequest request, CancellationToken token) =>
        ValidateCoreAsync(request, expectedGeneration: null, token);

    public Task<ConversionPreview> ValidateIfCurrentAsync(ConversionRequest request, long expectedGeneration, CancellationToken token) =>
        ValidateCoreAsync(request, expectedGeneration, token);

    private async Task<ConversionPreview> ValidateCoreAsync(ConversionRequest request, long? expectedGeneration, CancellationToken token)
    {
        using var ownCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        CancellationTokenSource? previousCts;
        CancellationTokenSource? previewCtsToCancel;
        long myGeneration;
        lock (gate)
        {
            if (expectedGeneration.HasValue && generation != expectedGeneration.Value)
            {
                throw new OperationCanceledException("Preview session was invalidated or superseded.");
            }
            myGeneration = ++generation;
            activeRequest = null;
            current = null;
            cachedPreview = null;
            previousCts = activeCts;
            activeCts = ownCts;
            previewCtsToCancel = activePreviewReadCts;
            activePreviewReadCts = null;
        }
        TryCancel(previousCts);
        TryCancel(previewCtsToCancel);

        try
        {
            var preview = await pipeline.PreviewAsync(request, ownCts.Token).ConfigureAwait(false);
            lock (gate)
            {
                if (generation != myGeneration || ownCts.IsCancellationRequested)
                {
                    throw new OperationCanceledException("Preview validation was superseded or invalidated.");
                }
                activeRequest = request;
                current = preview;
            }
            return preview;
        }
        finally
        {
            lock (gate)
            {
                if (ReferenceEquals(activeCts, ownCts))
                {
                    activeCts = null;
                }
            }
        }
    }

    private static void TryCancel(CancellationTokenSource? cts)
    {
        if (cts is null) return;
        try { cts.Cancel(); }
        catch (ObjectDisposedException) { }
    }
}
