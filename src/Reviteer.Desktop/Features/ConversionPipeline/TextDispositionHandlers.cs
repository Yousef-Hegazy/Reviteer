using Reviteer.Contracts;

namespace Reviteer.Desktop.Features.ConversionPipeline;

public sealed record ResetTextDispositionRequest(string ElementId, string CadLayer, bool ApplyToLayer);

public sealed class SetTextDispositionHandler(PreviewSession session, OverrideStore store) : OverrideHandler<TextDispositionOverride>(session, store)
{
    public override string Method => "preflight.setTextDisposition";

    protected override async Task SaveAsync(ConversionRequest request, TextDispositionOverride value, CancellationToken token)
    {
        var (_, preview, generation) = Session.CaptureActive();
        if (preview is null) throw new InvalidOperationException("Validate a conversion first.");
        var knownTextItems = preview.TextDiagnostics
            ?? CadTextExtractor.Apply([preview.RawCadGraph], preview.SemanticModel, ConversionOverrides.Empty, _ => "Unmapped", token).Diagnostics;
        var matchesTarget = value.ApplyToLayer
            ? knownTextItems.Any(t => string.Equals(t.Layer, value.CadLayer, StringComparison.OrdinalIgnoreCase))
            : knownTextItems.Any(t => string.Equals(t.Id, value.ElementId, StringComparison.Ordinal) && string.Equals(t.Layer, value.CadLayer, StringComparison.OrdinalIgnoreCase));
        if (!matchesTarget) throw new ArgumentException("Text disposition target does not match the preview.");
        if (!string.IsNullOrWhiteSpace(value.LevelName) && !preview.SemanticModel.Levels.Any(l => string.Equals(l.Name, value.LevelName, StringComparison.OrdinalIgnoreCase)))
        {
            throw new ArgumentException("Target level does not exist in the preview.");
        }

        await Store.SetTextDispositionAsync(request, value, token).ConfigureAwait(false);
        if (!Session.IsGenerationCurrent(generation))
        {
            await Store.ClearSessionOverridesAsync([request.OutputPath], false, CancellationToken.None).ConfigureAwait(false);
            throw new OperationCanceledException("Preview session was invalidated or superseded.");
        }
    }
}

public sealed class ResetTextDispositionHandler(PreviewSession session, OverrideStore store) : OverrideHandler<ResetTextDispositionRequest>(session, store)
{
    public override string Method => "preflight.resetTextDisposition";

    protected override async Task SaveAsync(ConversionRequest request, ResetTextDispositionRequest value, CancellationToken token)
    {
        var (_, preview, generation) = Session.CaptureActive();
        if (preview is null) throw new InvalidOperationException("Validate a conversion first.");
        await Store.ResetTextDispositionAsync(request, value.ElementId, value.ApplyToLayer, value.CadLayer, token).ConfigureAwait(false);
        if (!Session.IsGenerationCurrent(generation))
        {
            await Store.ClearSessionOverridesAsync([request.OutputPath], false, CancellationToken.None).ConfigureAwait(false);
            throw new OperationCanceledException("Preview session was invalidated or superseded.");
        }
    }
}
