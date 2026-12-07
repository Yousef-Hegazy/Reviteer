using Reviteer.Contracts;
using Reviteer.Desktop.Features.ConversionPipeline;
using Reviteer.Desktop.Features.ScopedMcp;

namespace Reviteer.Desktop.Features.AiProviders;

/// <summary>
/// The model decides, the host executes: AI mapping proposals are applied directly, and a blocked review hands
/// the blocker back to the model instead of stopping on a host-owned card.
/// </summary>
public sealed partial class GuidedQuestionService
{
    internal const int MaxAutoResolveTurnsPerOperation = 2;
    internal const int MaxAutoResolveTurnsPerIntent = 3;
    internal const int AutoResolveToolRounds = 6;

    /// <summary>Applies the AI's validated proposals for the current preview; true when the preview changed.</summary>
    private async Task<bool> ApplyAiMappingPlanAsync(Intent intent, CancellationToken token)
    {
        var plan = intent.MappingPlan;
        if (localBuildAuthority is null || plan is null)
            return false;

        ConversionRequest request;
        ConversionPreview? current;
        long revision;
        try
        {
            (request, current, revision) = preview.CaptureActive();
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        if (current?.Fingerprint is not { } fingerprint || revision != plan.Revision || revision != intent.PreviewRevision ||
            !string.Equals(fingerprint, plan.Fingerprint, StringComparison.Ordinal) ||
            !string.Equals(fingerprint, intent.Fingerprint, StringComparison.Ordinal))
        {
            return false;
        }

        var settled = await SettledAnswerLayersAsync(intent, current, request, token).ConfigureAwait(false);
        var proposals = plan.Proposals
            .Where(item => item.IsValid && !settled.Contains(item.CadLayer))
            .Select(item => new McpMappingProposalInput(item.CadLayer, item.Category, item.Family, item.LevelName,
                item.ElementId, item.ApplyToLayer, item.HeightMm, item.SillMm, "Proposed by the AI review."))
            .ToArray();
        if (proposals.Length == 0)
            return false;

        try
        {
            await localBuildAuthority.ApplyReviewedMappingsAsync(
                new LocalMappingApplyRequest(intent.Id, revision, fingerprint, proposals), token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or IOException
            or UnauthorizedAccessException or McpToolException)
        {
            lock (intent.Sync)
                intent.ErrorDetail = BoundedDetail($"AI mapping proposals were not applied: {exception.GetType().Name}.");
            return false;
        }

        lock (intent.Sync)
        {
            intent.MappingPlan = null;
            intent.Sequence++;
        }
        return true;
    }

    private void AdoptCurrentPreview(Intent intent)
    {
        try
        {
            var (request, current, revision) = preview.CaptureActive();
            if (current?.Fingerprint is not { } fingerprint || !SameGuidedRequest(intent.Request, request))
                return;
            lock (intent.Sync)
            {
                intent.Fingerprint = fingerprint;
                intent.PreviewRevision = revision;
            }
        }
        catch (InvalidOperationException)
        {
            // No active preview: the next answer takes the normal preview-changed path.
        }
    }

    /// <summary>CAD layers already settled by a resolved user answer; the AI may not override them.</summary>
    private async Task<HashSet<string>> SettledAnswerLayersAsync(
        Intent intent, ConversionPreview current, ConversionRequest request, CancellationToken token)
    {
        var settled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var resolved = intent.Session.GetQuestionRecords()
            .Where(item => item.Status == GuidedDecisionStatus.Resolved && item.ChosenOptionId is not null)
            .ToArray();
        if (resolved.Length == 0)
            return settled;

        var mappingEvidence = await BuildGuidedMappingEvidenceAsync(current, request, token).ConfigureAwait(false);
        var layerByElementId = current.RawCadGraph.Entities
            .Where(entity => !string.IsNullOrWhiteSpace(entity.Id) && !string.IsNullOrWhiteSpace(entity.Layer))
            .GroupBy(entity => entity.Id, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First().Layer, StringComparer.Ordinal);
        var preflight = BuildGuidedPreflightEvidence(current);
        foreach (var record in resolved)
        {
            var evidenceIds = record.Question.EvidenceIds.ToHashSet(StringComparer.Ordinal);
            foreach (var id in preflight.Where(item => evidenceIds.Contains(item.Evidence.Id)).SelectMany(item => item.SourceElementIds))
            {
                if (layerByElementId.TryGetValue(id, out var layer))
                    settled.Add(layer);
            }
            foreach (var id in evidenceIds)
            {
                if (mappingEvidence.ProfileLayerByEvidenceId.GetValueOrDefault(id) is { } layer)
                    settled.Add(layer);
            }
        }
        return settled;
    }

    private static string? BlockerKey(GuidedIntentSnapshot snapshot) =>
        snapshot.SimplifiedRecovery?.FirstBlocker is { } blocker ? $"{blocker.Kind}|{blocker.CadLayerName}" : null;

    private static bool ShouldAutoResolve(Intent intent, GuidedQuestionCommand payload, GuidedIntentSnapshot snapshot)
    {
        if (payload.Operation is "revalidate" or "reset" || snapshot.State != GuidedIntentState.SimplifiedRecovery ||
            snapshot.SimplifiedRecovery is not { PartialExportProposal: null, FirstBlocker: { } blocker } ||
            // A verify step the user chose is theirs to finish; the AI is not re-run behind their back.
            blocker.Kind == GuidedRecoveryBlockerKind.VerificationPending ||
            blocker.NextAction is not (GuidedRecoveryAction.ConfirmMapping or GuidedRecoveryAction.ProvideVerifiedInformation))
        {
            return false;
        }
        lock (intent.Sync)
        {
            if (intent.AutoResolveTurns >= MaxAutoResolveTurnsPerIntent ||
                intent.Budget?.Status == GuidedBudgetStatus.Refused)
            {
                return false;
            }
            // Never pay twice for the same unchanged blocker.
            return intent.AutoResolveTurns == 0 || intent.AutoResolveApplied ||
                !string.Equals(intent.AutoResolveLastBlockerKey, BlockerKey(snapshot), StringComparison.Ordinal);
        }
    }

    private async Task<GuidedIntentSnapshot> RunAutoResolveTurnAsync(
        Intent intent,
        GuidedIntentSnapshot snapshot,
        GuidedQuestionCommand payload,
        Action<GuidedIntentSnapshot> progress,
        CancellationToken token)
    {
        lock (intent.Sync)
        {
            intent.AutoResolveTurns++;
            intent.AutoResolveApplied = false;
            intent.AutoResolveLastBlockerKey = BlockerKey(snapshot);
        }
        var note = BuildAutoResolveNote(intent, snapshot);
        var forced = payload with { Operation = "run", AnswerText = null, Note = note };
        return await RunAsync(intent, forced, progress, token, forceAiTurn: true).ConfigureAwait(false);
    }

    private static string BuildAutoResolveNote(Intent intent, GuidedIntentSnapshot snapshot)
    {
        var ar = intent.Locale == "ar";
        var blocker = snapshot.SimplifiedRecovery!.FirstBlocker!;
        var layer = string.IsNullOrWhiteSpace(blocker.CadLayerName) ? "?" : blocker.CadLayerName;
        var category = string.IsNullOrWhiteSpace(blocker.SuggestedCategory) ? "-" : blocker.SuggestedCategory;
        var limit = intent.Session.QuestionLimitReached;
        var blocked = snapshot.ErrorDetail is { Length: > 0 } detail ? detail : string.Empty;
        var text = ar
            ? $"الطبقة غير المحسومة: {layer} (النوع: {blocker.Kind}، الفئة المقترحة: {category}). {blocked} " +
              "افحص هذه الطبقة فقط بقراءات موجهة من أدوات الرسم وليس الرسم كله. ثم إما طبّق تعيينًا بأداة اقتراح التعيين (يُطبَّق مباشرة) " +
              (limit ? "(لا يُسمح بأسئلة إضافية فاستخدم الأداة)." : "أو اطرح سؤالًا واحدًا بخيارات محددة وخيار موصى به.")
            : $"Unresolved layer: {layer} (blocker: {blocker.Kind}, suggested category: {category}). {blocked} " +
              "Inspect only this layer with targeted drawing reads, not the whole drawing. Then either apply a mapping with the mapping proposal tool (it is applied directly) " +
              (limit ? "(no more questions are allowed, so you must use the mapping proposal tool)." : "or ask the user ONE question with concrete options and a recommended option.");
        return text.Length <= ConversionQuestionContext.FollowUpNoteLimit
            ? text
            : text[..ConversionQuestionContext.FollowUpNoteLimit];
    }
}
