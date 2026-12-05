using System.Runtime.Versioning;
using System.Text.Json;
using Reviteer.Contracts;
using Reviteer.Desktop.Features.AiProviders;
using Reviteer.Desktop.Features.Health;
using Reviteer.Desktop.Features.ScopedMcp;

namespace Reviteer.Desktop.Features.ConversionPipeline;

public abstract class LocalBuildAuthorityHandler(ConversionJobs jobs) : ConversionHandler(jobs)
{
    protected static void ReportGuidedProgress(
        GuidedIntentSnapshot? snapshot,
        string intentId,
        Action<string> reportProgress)
    {
        if (snapshot is null)
            return;

        var payload = JsonSerializer.Serialize(new
        {
            method = "ai.guidedQuestions",
            intentId,
            sequence = snapshot.Sequence,
            snapshot
        }, JsonOptions);
        try
        {
            reportProgress(payload);
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException)
        {
            // Local build state is durable even when the renderer disconnects during progress delivery.
        }
    }
}

public sealed class LocalBuildReviewHandler(LocalBuildAuthorityService authority, ConversionJobs jobs) : LocalBuildAuthorityHandler(jobs)
{
    public override string Method => "conversion.build.review";

    public override async Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        var result = await authority.GetReviewAsync(Parse<LocalBuildReviewRequest>(request).IntentId, cancellationToken).ConfigureAwait(false);
        return await Reply(request, result).ConfigureAwait(false);
    }
}

public sealed class LocalBuildApproveHandler(LocalBuildAuthorityService authority, ConversionJobs jobs) : LocalBuildAuthorityHandler(jobs)
{
    public override string Method => "conversion.build.approve";

    public override async Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        var result = await authority.ApproveBuildAsync(Parse<LocalBuildApprovalRequest>(request), cancellationToken).ConfigureAwait(false);
        return await Reply(request, result).ConfigureAwait(false);
    }
}

public sealed class LocalPartialExportConsentHandler(LocalBuildAuthorityService authority, ConversionJobs jobs) : LocalBuildAuthorityHandler(jobs)
{
    public override string Method => "conversion.build.partialExportConsent";

    public override async Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        var result = await authority.SetPartialExportConsentAsync(Parse<LocalPartialExportConsentRequest>(request), cancellationToken).ConfigureAwait(false);
        return await Reply(request, result).ConfigureAwait(false);
    }
}

[SupportedOSPlatform("windows")]
public sealed class LocalBuildStartHandler(
    LocalBuildAuthorityService authority,
    GuidedQuestionService guided,
    ConversionJobs jobs) : LocalBuildAuthorityHandler(jobs), IProgressIpcRequestHandler
{
    public override string Method => "conversion.build.startApproved";

    public override Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken) =>
        HandleAsync(request, static _ => { }, cancellationToken);

    public async Task<IpcResponseEnvelope> HandleAsync(
        IpcRequestEnvelope request,
        Action<string> reportProgress,
        CancellationToken cancellationToken)
    {
        var result = await authority.StartApprovedBuildAsync(Parse<LocalBuildStartRequest>(request), cancellationToken).ConfigureAwait(false);
        var snapshot = guided.RecordLocalBuildAccepted(result);
        ReportGuidedProgress(snapshot, result.IntentId, reportProgress);
        return await Reply(request, result).ConfigureAwait(false);
    }
}

public sealed class LocalMappingApplyHandler(LocalBuildAuthorityService authority, ConversionJobs jobs) : LocalBuildAuthorityHandler(jobs)
{
    public override string Method => "conversion.mapping.applyReviewed";

    public override async Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        var result = await authority.ApplyReviewedMappingsAsync(Parse<LocalMappingApplyRequest>(request), cancellationToken).ConfigureAwait(false);
        return await Reply(request, result).ConfigureAwait(false);
    }
}

[SupportedOSPlatform("windows")]
public sealed class LocalBuildStatusHandler(
    LocalBuildAuthorityService authority,
    GuidedQuestionService guided,
    ConversionJobs jobs) : LocalBuildAuthorityHandler(jobs), IProgressIpcRequestHandler
{
    public override string Method => "conversion.build.status";

    public override Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken) =>
        HandleAsync(request, static _ => { }, cancellationToken);

    public async Task<IpcResponseEnvelope> HandleAsync(
        IpcRequestEnvelope request,
        Action<string> reportProgress,
        CancellationToken cancellationToken)
    {
        var buildRequest = Parse<LocalBuildJobRequest>(request);
        var result = await authority.GetBuildStatusAsync(buildRequest, cancellationToken).ConfigureAwait(false);
        var snapshot = guided.RecordLocalBuildStatus(buildRequest, result);
        ReportGuidedProgress(snapshot, buildRequest.IntentId, reportProgress);
        return await Reply(request, result).ConfigureAwait(false);
    }
}

public sealed class LocalBuildCancelHandler(LocalBuildAuthorityService authority, ConversionJobs jobs) : LocalBuildAuthorityHandler(jobs)
{
    public override string Method => "conversion.build.cancel";

    public override async Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        var result = await authority.CancelBuildAsync(Parse<LocalBuildJobRequest>(request), cancellationToken).ConfigureAwait(false);
        return await Reply(request, result).ConfigureAwait(false);
    }
}

public sealed class LocalReopenQaHandler(LocalBuildAuthorityService authority, ConversionJobs jobs) : LocalBuildAuthorityHandler(jobs)
{
    public override string Method => "conversion.qa.reopen";

    public override async Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        var result = await authority.ReopenForQaAsync(Parse<LocalBuildJobRequest>(request), cancellationToken).ConfigureAwait(false);
        return await Reply(request, result).ConfigureAwait(false);
    }
}
