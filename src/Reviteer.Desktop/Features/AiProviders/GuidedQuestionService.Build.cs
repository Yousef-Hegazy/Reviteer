using Reviteer.Contracts;

namespace Reviteer.Desktop.Features.AiProviders;

public sealed partial class GuidedQuestionService
{
    public GuidedIntentSnapshot? RecordLocalBuildAccepted(LocalBuildStartResult accepted)
    {
        ArgumentNullException.ThrowIfNull(accepted);
        if (string.IsNullOrWhiteSpace(accepted.IntentId) || string.IsNullOrWhiteSpace(accepted.JobId) ||
            accepted.ApprovedRevision <= 0 || string.IsNullOrWhiteSpace(accepted.ApprovedFingerprint))
            return null;

        var intent = Volatile.Read(ref active);
        if (intent is null || !string.Equals(intent.Id, accepted.IntentId, StringComparison.Ordinal))
            return null;

        GuidedIntentSnapshot snapshot;
        lock (intent.Sync)
        {
            var sameAcceptedJob = intent.AcceptedBuildJobId == accepted.JobId &&
                intent.PreviewRevision == accepted.ApprovedRevision &&
                string.Equals(intent.Fingerprint, accepted.ApprovedFingerprint, StringComparison.Ordinal);
            if (intent.AcceptedBuildJobId is not null && !sameAcceptedJob &&
                intent.PreviewRevision == accepted.ApprovedRevision &&
                string.Equals(intent.Fingerprint, accepted.ApprovedFingerprint, StringComparison.Ordinal))
                return null;

            intent.Fingerprint = accepted.ApprovedFingerprint;
            intent.PreviewRevision = accepted.ApprovedRevision;
            intent.AcceptedBuildJobId = accepted.JobId;
            intent.State = GuidedIntentState.Building;
            intent.Reason = GuidedIntentReason.BuildAccepted;
            intent.NextAction = GuidedNextAction.MonitorBuild;
            intent.ErrorCode = AiProviderErrorCode.None;
            intent.Retryable = false;
            if (!sameAcceptedJob)
                intent.Sequence++;

            snapshot = CreateSnapshot(intent, 0, IsPreviewCurrent(intent));
        }

        return snapshot;
    }

    public GuidedIntentSnapshot? RecordLocalBuildStatus(LocalBuildJobRequest request, LocalBuildStatusResult status)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(status);
        var intent = Volatile.Read(ref active);
        if (intent is null || intent.Id != request.IntentId)
            return null;

        var transition = status.Status.ToLowerInvariant() switch
        {
            "running" or "queued" => (GuidedIntentState.Building, GuidedIntentReason.BuildAccepted,
                GuidedNextAction.MonitorBuild, AiProviderErrorCode.None, false),
            "completed" => (GuidedIntentState.Completed, GuidedIntentReason.None,
                GuidedNextAction.None, AiProviderErrorCode.None, false),
            "failed" => (GuidedIntentState.Failed, GuidedIntentReason.BuildFailed,
                GuidedNextAction.ReviewInAdvanced, AiProviderErrorCode.ToolExecutionFailed, false),
            "cancelled" => (GuidedIntentState.Cancelled, GuidedIntentReason.Cancelled,
                GuidedNextAction.None, AiProviderErrorCode.Cancelled, false),
            _ => (GuidedIntentState.Retryable, GuidedIntentReason.BuildFailed,
                GuidedNextAction.MonitorBuild, AiProviderErrorCode.IncompleteResponse, true)
        };

        lock (intent.Sync)
        {
            if (intent.AcceptedBuildJobId != status.JobId || intent.PreviewRevision != request.ApprovedRevision ||
                !string.Equals(intent.Fingerprint, request.ApprovedFingerprint, StringComparison.Ordinal))
                return null;

            var changed = intent.State != transition.Item1 || intent.Reason != transition.Item2 ||
                intent.NextAction != transition.Item3 || intent.ErrorCode != transition.Item4 ||
                intent.Retryable != transition.Item5;
            intent.State = transition.Item1;
            intent.Reason = transition.Item2;
            intent.NextAction = transition.Item3;
            intent.ErrorCode = transition.Item4;
            intent.Retryable = transition.Item5;
            if (changed)
                intent.Sequence++;

            return CreateSnapshot(intent, 0, IsPreviewCurrent(intent));
        }
    }
}
