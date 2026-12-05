using System.Text.Json.Nodes;
using Reviteer.Contracts;
using Reviteer.Desktop.Features.ScopedMcp;
using Reviteer.Standards.Features.PdfImporter;

namespace Reviteer.Desktop.Features.AiProviders;

public sealed class ManagedCloudOcrProxy(
    IEnumerable<IAiProviderClient> clients,
    IManagedSessionCredentialProvider? sessions = null,
    IRevitReadinessService? readiness = null) : ICloudOcrProxy
{
    private readonly ManagedDeepSeekGatewayClient? gateway = clients.OfType<ManagedDeepSeekGatewayClient>().SingleOrDefault();
    public bool IsAvailable => gateway?.IsConfigured == true;

    public async Task<CloudOcrPageResult> RecognizePageAsync(byte[] png, string jobId, int pageCount, int pageNumber, CancellationToken cancellationToken)
    {
        if (gateway is not { IsConfigured: true })
            throw new InvalidOperationException("Managed OCR is unavailable.");
        if (readiness is null || !(await readiness.CheckAsync(cancellationToken).ConfigureAwait(false)).Ready)
            throw new InvalidOperationException("Open Revit and connect the add-in before using cloud OCR.");
        var session = sessions is null ? null : await sessions.GetSessionCredentialAsync(cancellationToken).ConfigureAwait(false);
        if (session is null)
            throw new InvalidOperationException("Sign in to Reviteer before using cloud OCR.");
        return await gateway.RecognizePageAsync(png, jobId, pageCount, pageNumber, session, cancellationToken).ConfigureAwait(false);
    }

    public async Task CloseAsync(string jobId, CancellationToken cancellationToken)
    {
        if (gateway is not { IsConfigured: true } || sessions is null)
            return;
        var session = await sessions.GetSessionCredentialAsync(cancellationToken).ConfigureAwait(false);
        if (session is null)
            return;
        var context = new AiProviderExecutionContext(
            AiProviderKind.ManagedDeepSeek, CredentialCustodyMode.ServerCustody, string.Empty,
            managedSessionToken: session.SessionToken, hardwareFingerprintHash: session.HardwareFingerprintHash);
        await gateway.SendBudgetAsync("close", new JsonObject { ["jobId"] = jobId }, context, cancellationToken).ConfigureAwait(false);
    }
}
