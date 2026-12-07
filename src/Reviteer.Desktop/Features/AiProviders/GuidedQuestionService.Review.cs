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
        ConversionPreview? current;
        long revision;
        try
        {
            (_, current, revision) = preview.CaptureActive();
        }
        catch (InvalidOperationException)
        {
            return await PublishPreviewChangedAsync(intent, progress).ConfigureAwait(false);
        }
        if (current is null || revision != intent.PreviewRevision ||
            !string.Equals(current.Fingerprint, intent.Fingerprint, StringComparison.Ordinal))
        {
            return await PublishPreviewChangedAsync(intent, progress).ConfigureAwait(false);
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
            return PublishSimplifiedRecovery(intent, GuidedIntentReason.BuildPlanUnavailable,
                new(GuidedRecoveryBlockerKind.BuildPlanUnavailable, null, [], null, null, GuidedRecoveryAction.RecheckDrawing),
                null, progress);
        }

        if (preview.CurrentRevision != revision ||
            !string.Equals(preview.Current?.Fingerprint, current.Fingerprint, StringComparison.Ordinal))
        {
            return await PublishPreviewChangedAsync(intent, progress).ConfigureAwait(false);
        }

        var request = preview.ActiveRequest;
        var preflightEvidence = BuildGuidedPreflightEvidence(current);
        var mappingEvidence = await BuildGuidedMappingEvidenceAsync(current, request, token).ConfigureAwait(false);
        if (preview.CurrentRevision != revision ||
            !string.Equals(preview.Current?.Fingerprint, current.Fingerprint, StringComparison.Ordinal))
            return await PublishPreviewChangedAsync(intent, progress).ConfigureAwait(false);

        var unresolvedMappingCount = CountUnresolvedMappings(current);
        // Text labels that matched no room are warnings in the plan summary, not blockers.
        // A "keep the current mapping" answer the profile cannot back is the user's stated choice: it is listed as an
        // assumption in the plan, never a blocker the user cannot clear in Simplified.
        var unsupportedMappingAnswers = intent.Session.CountUnverifiedExistingMappingAnswers(mappingEvidence.VerifiedProfileEvidenceIds);
        var defaultedItemCount = CountDefaultedItems(current) + intent.Session.ParkedDecisionCount + preflight.TextReviewCount +
            unsupportedMappingAnswers;
        // The AI has had its turn: a layer it left unmapped is not built (it shows as excluded content), it does not block.
        // Only hard errors and questions still waiting for the user stop the review.
        var unresolvedCount = preflight.RedCount + intent.Session.GetUnresolvedDecisions().Count;
        var hasBuildableGeometry = preflight.BuildSummary.BuildableGeometryCount > 0;
        LocalBuildReview? localReview = null;
        if (hasBuildableGeometry)
        {
            if (localBuildAuthority is null)
            {
                return await PublishPlanUnavailableAsync(intent, current, preflight, unresolvedCount, mappingEvidence, progress, token).ConfigureAwait(false);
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
                return await PublishPlanUnavailableAsync(intent, current, preflight, unresolvedCount, mappingEvidence, progress, token).ConfigureAwait(false);
            }

            if (localReview.Revision != revision ||
                !string.Equals(localReview.Fingerprint, current.Fingerprint, StringComparison.Ordinal) ||
                preview.CurrentRevision != revision ||
                !string.Equals(preview.Current?.Fingerprint, current.Fingerprint, StringComparison.Ordinal))
            {
                return await PublishPreviewChangedAsync(intent, progress).ConfigureAwait(false);
            }
        }

        var hasPartialContent = localReview?.HasPartialContent == true;
        var partialRequested = intent.Session.PartialExportProposed;
        var partialConsentSatisfied = hasPartialContent && partialRequested && localReview?.PartialExportApproved == true;
        var fullBuildBlocked = hasPartialContent && intent.Session.FullBuildRequired;
        var partialProposal = hasPartialContent && partialRequested && !partialConsentSatisfied &&
            localReview is not null
                ? CreatePartialExportProposal(current, preflight, mappingEvidence, localReview)
                : null;
        lock (intent.Sync)
        {
            intent.BuildScope = partialConsentSatisfied
                ? GuidedBuildScopeState.PartialExportApproved
                : partialRequested && hasPartialContent
                    ? GuidedBuildScopeState.PartialExportProposed
                    : GuidedBuildScopeState.FullBuildRequired;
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
            Validated: hasBuildableGeometry && unresolvedCount == 0 && localReview is not null &&
                (!hasPartialContent || partialRequested || partialConsentSatisfied),
            mappingEvidence.BuiltCategories,
            mappingEvidence.Source,
            mappingEvidence.VerifiedProfileMappingCount,
            mappingEvidence.VerifiedOverrideMappingCount);
        lock (intent.Sync)
            intent.BuildPlan = buildPlan;

        await AttachPlanSummaryAsync(intent, buildPlan, token).ConfigureAwait(false);
        await CloseBudgetAsync(intent, token).ConfigureAwait(false);
        if (!hasBuildableGeometry)
            return PublishSimplifiedRecovery(intent, GuidedIntentReason.NoBuildableOutput,
                CreateFirstRecoveryBlocker(intent, current, preflightEvidence, mappingEvidence, 0,
                    fullBuildBlocked: false, GuidedIntentReason.NoBuildableOutput),
                null, progress);
        if (unresolvedCount > 0)
        {
            var reason = intent.Session.GetUnresolvedDecisions().FirstOrDefault()?.Reason ?? GuidedIntentReason.EvidenceRequired;
            return PublishSimplifiedRecovery(intent, reason,
                CreateFirstRecoveryBlocker(intent, current, preflightEvidence, mappingEvidence,
                    preflight.BuildSummary.BuildableGeometryCount, false, reason),
                partialProposal, progress,
                BoundedDetail($"Blocked: red={preflight.RedCount}, unresolvedMappings={unresolvedMappingCount}, " +
                    $"openDecisions={intent.Session.GetUnresolvedDecisions().Count}, unverifiedKeepExisting={unsupportedMappingAnswers}, " +
                    $"applyFailures={intent.Session.DescribeApplyFailures()}"));
        }
        if (localReview is null)
            return PublishSimplifiedRecovery(intent, GuidedIntentReason.BuildPlanUnavailable,
                CreateFirstRecoveryBlocker(intent, current, preflightEvidence, mappingEvidence,
                    preflight.BuildSummary.BuildableGeometryCount, false, GuidedIntentReason.BuildPlanUnavailable), null, progress);
        if (fullBuildBlocked)
        {
            // Nothing is unresolved, so what remains is content the builder cannot use (dropped geometry, ignored
            // layers). No answer or AI turn can change that: offer "Build what is ready" (still needs explicit consent).
            intent.Session.ProposePartialExport();
            lock (intent.Sync) intent.BuildScope = GuidedBuildScopeState.PartialExportProposed;
            // No blocker card: it would only invite another paid AI turn that cannot change the outcome.
            return PublishSimplifiedRecovery(intent, GuidedIntentReason.PartialExportApprovalRequired,
                null, CreatePartialExportProposal(current, preflight, mappingEvidence, localReview), progress);
        }
        if (partialProposal is not null)
            return PublishSimplifiedRecovery(intent, GuidedIntentReason.PartialExportApprovalRequired,
                null, partialProposal, progress);

        lock (intent.Sync) intent.SimplifiedRecovery = null;
        return PublishState(intent, GuidedIntentState.ReadyForApproval, GuidedIntentReason.ReviewReady,
            GuidedNextAction.ApproveBuild, progress, AiProviderErrorCode.None, retryable: false);
    }

    private async Task<GuidedIntentSnapshot> PublishPlanUnavailableAsync(
        Intent intent,
        ConversionPreview current,
        PreflightSnapshotPayload preflight,
        int unresolvedCount,
        GuidedMappingEvidence mappingEvidence,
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
                Validated: false,
                mappingEvidence.BuiltCategories,
                mappingEvidence.Source,
                mappingEvidence.VerifiedProfileMappingCount,
                mappingEvidence.VerifiedOverrideMappingCount);
        }
        await CloseBudgetAsync(intent, token).ConfigureAwait(false);
        return PublishSimplifiedRecovery(intent, GuidedIntentReason.BuildPlanUnavailable,
            CreateFirstRecoveryBlocker(intent, current, BuildGuidedPreflightEvidence(current), mappingEvidence,
                preflight.BuildSummary.BuildableGeometryCount, false, GuidedIntentReason.BuildPlanUnavailable), null, progress);
    }

    private GuidedIntentSnapshot PublishSimplifiedRecovery(
        Intent intent,
        GuidedIntentReason reason,
        GuidedRecoveryBlocker? firstBlocker,
        GuidedPartialExportProposal? partialExportProposal,
        Action<GuidedIntentSnapshot> progress,
        string? errorDetail = null)
    {
        var recovery = new GuidedSimplifiedRecovery(
            intent.Session.QuestionLimitReached || intent.Session.QuestionLimitExceeded,
            intent.BuildScope == GuidedBuildScopeState.FullBuildRequired,
            intent.BuildScope,
            firstBlocker,
            partialExportProposal);
        lock (intent.Sync) intent.SimplifiedRecovery = recovery;
        var action = partialExportProposal is { Approved: false } && firstBlocker is null
            ? GuidedNextAction.ReviewPartialExport
            : GuidedNextAction.ResolveLocalBlocker;
        return PublishState(intent, GuidedIntentState.SimplifiedRecovery, reason, action,
            progress, AiProviderErrorCode.None, retryable: false, errorDetail);
    }

    private static int CountDefaultedItems(ConversionPreview current) => current.Diagnostics
        .Where(diagnostic => diagnostic.ReasonCode == PreflightReasonCodes.FallbackFamily ||
            diagnostic.HeightSource is HeightSourceTier.ProfileDefault or HeightSourceTier.LevelBinding)
        .Select(diagnostic => diagnostic.ElementId)
        .Distinct(StringComparer.Ordinal)
        .Count();

    private static int CountUnresolvedMappings(ConversionPreview current) => current.Diagnostics
        .Where(diagnostic => diagnostic.Severity == PreflightSeverity.Amber &&
            diagnostic.ReasonCode != PreflightReasonCodes.FallbackFamily &&
            // A deviation is geometry the builder dropped for its (already chosen) category, not a mapping decision.
            diagnostic.ReasonCode != PreflightReasonCodes.Deviation &&
            !string.Equals(diagnostic.SuggestedRemappings.FirstOrDefault()?.Category, "Ignore", StringComparison.OrdinalIgnoreCase))
        .Select(diagnostic => diagnostic.ElementId)
        .Distinct(StringComparer.Ordinal)
        .Count();

    private async Task<GuidedIntentSnapshot> PublishPreviewChangedAsync(Intent intent, Action<GuidedIntentSnapshot> progress)
    {
        lock (intent.Sync)
        {
            intent.BuildPlan = null;
            intent.MappingPlan = null;
            intent.PlanSummary = null;
            intent.SimplifiedRecovery = CreatePreviewChangedRecovery(intent);
        }
        await CloseBudgetAsync(intent, CancellationToken.None).ConfigureAwait(false);
        return PublishState(intent, GuidedIntentState.SimplifiedRecovery, GuidedIntentReason.PreviewChanged,
            GuidedNextAction.ContinueCheck, progress, AiProviderErrorCode.None, retryable: false);
    }
}
