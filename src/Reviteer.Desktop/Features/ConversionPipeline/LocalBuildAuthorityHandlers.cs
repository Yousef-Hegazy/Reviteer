using Reviteer.Contracts;
using Reviteer.Desktop.Features.ScopedMcp;

namespace Reviteer.Desktop.Features.ConversionPipeline;

public abstract class LocalBuildAuthorityHandler(ConversionJobs jobs) : ConversionHandler(jobs);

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

public sealed class LocalBuildStartHandler(LocalBuildAuthorityService authority, ConversionJobs jobs) : LocalBuildAuthorityHandler(jobs)
{
    public override string Method => "conversion.build.startApproved";

    public override async Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        var result = await authority.StartApprovedBuildAsync(Parse<LocalBuildStartRequest>(request), cancellationToken).ConfigureAwait(false);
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

public sealed class LocalBuildStatusHandler(LocalBuildAuthorityService authority, ConversionJobs jobs) : LocalBuildAuthorityHandler(jobs)
{
    public override string Method => "conversion.build.status";

    public override async Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        var result = await authority.GetBuildStatusAsync(Parse<LocalBuildJobRequest>(request), cancellationToken).ConfigureAwait(false);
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
