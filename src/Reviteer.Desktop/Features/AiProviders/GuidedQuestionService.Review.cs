using Reviteer.Contracts;
using Reviteer.Desktop.Features.ConversionPipeline;
using Reviteer.Desktop.Features.ScopedMcp;
using Reviteer.Enrichment.Features.PreflightDiagnostics;

namespace Reviteer.Desktop.Features.AiProviders;

public sealed partial class GuidedQuestionService
{
    private async Task<GuidedIntentSnapshot> ValidateCurrentBuildPlanAsync(
        Intent intent,
        Action<GuidedIntentSnapshot> progress,
        CancellationToken token)
    {
        var (_, current, revision) = preview.CaptureActive();
        if (current is null || revision != intent.PreviewRevision ||
            !string.Equals(current.Fingerprint, intent.Fingerprint, StringComparison.Ordinal))
        {
            await CloseBudgetAsync(intent, token).ConfigureAwait(false);
            return PublishState(intent, GuidedIntentState.Failed, GuidedIntentReason.PreviewChanged,
                GuidedNextAction.Retry, progress, AiProviderErrorCode.ValidationError, retryable: false);
        }

        PreflightSnapshotPayload preflight;
        try
        {
            preflight = PreflightSnapshotBuilder.Build(current, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or IOException)
        {
            await CloseBudgetAsync(intent, token).ConfigureAwait(false);
            return PublishState(intent, GuidedIntentState.AdvancedRequired, GuidedIntentReason.BuildPlanUnavailable,
                GuidedNextAction.ReviewInAdvanced, progress, AiProviderErrorCode.None, retryable: false);
        }

        if (preview.CurrentRevision != revision ||
            !string.Equals(preview.Current?.Fingerprint, current.Fingerprint, StringComparison.Ordinal))
        {
            await CloseBudgetAsync(intent, token).ConfigureAwait(false);
            return PublishState(intent, GuidedIntentState.Failed, GuidedIntentReason.PreviewChanged,
                GuidedNextAction.Retry, progress, AiProviderErrorCode.ValidationError, retryable: false);
        }

        var unresolvedMappingCount = current.Diagnostics
            .Where(diagnostic => diagnostic.Severity == PreflightSeverity.Amber)
            .Select(diagnostic => diagnostic.ElementId)
            .Distinct(StringComparer.Ordinal)
            .Count();
        var defaultedItemCount = current.Diagnostics
            .Where(diagnostic => diagnostic.ReasonCode == PreflightReasonCodes.FallbackFamily ||
                diagnostic.HeightSource is HeightSourceTier.ProfileDefault or HeightSourceTier.LevelBinding)
            .Select(diagnostic => diagnostic.ElementId)
            .Distinct(StringComparer.Ordinal)
            .Count();
        var unresolvedCount = preflight.RedCount + preflight.TextReviewCount + unresolvedMappingCount +
            intent.Session.GetUnresolvedDecisions().Count;
        var hasBuildableGeometry = preflight.BuildSummary.BuildableGeometryCount > 0;
        LocalBuildReview? localReview = null;
        if (hasBuildableGeometry)
        {
            if (localBuildAuthority is null)
            {
                return await PublishPlanUnavailableAsync(intent, current, preflight, unresolvedCount, progress, token).ConfigureAwait(false);
            }

            try
            {
                localReview = await localBuildAuthority.GetReviewAsync(intent.Id, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or IOException
                or UnauthorizedAccessException or McpToolException)
            {
                return await PublishPlanUnavailableAsync(intent, current, preflight, unresolvedCount, progress, token).ConfigureAwait(false);
            }

            if (localReview.Revision != revision ||
                !string.Equals(localReview.Fingerprint, current.Fingerprint, StringComparison.Ordinal) ||
                preview.CurrentRevision != revision ||
                !string.Equals(preview.Current?.Fingerprint, current.Fingerprint, StringComparison.Ordinal))
            {
                await CloseBudgetAsync(intent, token).ConfigureAwait(false);
                return PublishState(intent, GuidedIntentState.Failed, GuidedIntentReason.PreviewChanged,
                    GuidedNextAction.Retry, progress, AiProviderErrorCode.ValidationError, retryable: false);
            }
        }

        var buildPlan = new GuidedBuildPlanSummary(
            revision,
            preflight.BuildSummary.BuildableGeometryCount,
            preflight.ExcludedSummary.ElementCount,
            defaultedItemCount,
            unresolvedCount,
            preflight.BuildSummary.MissingCategories,
            localReview?.HasPartialContent,
            localReview?.OutputExists,
            Validated: hasBuildableGeometry && unresolvedCount == 0 && localReview is not null);
        lock (intent.Sync)
            intent.BuildPlan = buildPlan;

        await CloseBudgetAsync(intent, token).ConfigureAwait(false);
        if (!hasBuildableGeometry)
            return PublishState(intent, GuidedIntentState.AdvancedRequired, GuidedIntentReason.NoBuildableOutput,
                GuidedNextAction.ReviewInAdvanced, progress, AiProviderErrorCode.None, retryable: false);
        if (unresolvedCount > 0)
            return PublishState(intent, GuidedIntentState.AdvancedRequired, GuidedIntentReason.EvidenceRequired,
                GuidedNextAction.ReviewInAdvanced, progress, AiProviderErrorCode.None, retryable: false);
        if (localReview is null)
            return PublishState(intent, GuidedIntentState.AdvancedRequired, GuidedIntentReason.BuildPlanUnavailable,
                GuidedNextAction.ReviewInAdvanced, progress, AiProviderErrorCode.None, retryable: false);

        return PublishState(intent, GuidedIntentState.ReadyForApproval, GuidedIntentReason.ReviewReady,
            GuidedNextAction.ApproveBuild, progress, AiProviderErrorCode.None, retryable: false);
    }

    private async Task<GuidedIntentSnapshot> PublishPlanUnavailableAsync(
        Intent intent,
        ConversionPreview current,
        PreflightSnapshotPayload preflight,
        int unresolvedCount,
        Action<GuidedIntentSnapshot> progress,
        CancellationToken token)
    {
        lock (intent.Sync)
        {
            intent.BuildPlan = new GuidedBuildPlanSummary(
                intent.PreviewRevision,
                preflight.BuildSummary.BuildableGeometryCount,
                preflight.ExcludedSummary.ElementCount,
                CountDefaultedItems(current),
                unresolvedCount,
                preflight.BuildSummary.MissingCategories,
                PartialExportAvailable: null,
                OutputExists: null,
                Validated: false);
        }
        await CloseBudgetAsync(intent, token).ConfigureAwait(false);
        return PublishState(intent, GuidedIntentState.AdvancedRequired, GuidedIntentReason.BuildPlanUnavailable,
            GuidedNextAction.ReviewInAdvanced, progress, AiProviderErrorCode.None, retryable: false);
    }

    private static int CountDefaultedItems(ConversionPreview current) => current.Diagnostics
        .Where(diagnostic => diagnostic.ReasonCode == PreflightReasonCodes.FallbackFamily ||
            diagnostic.HeightSource is HeightSourceTier.ProfileDefault or HeightSourceTier.LevelBinding)
        .Select(diagnostic => diagnostic.ElementId)
        .Distinct(StringComparer.Ordinal)
        .Count();
}
