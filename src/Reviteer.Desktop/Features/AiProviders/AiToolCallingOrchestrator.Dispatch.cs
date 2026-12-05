using System.Diagnostics;
using Reviteer.Contracts;

namespace Reviteer.Desktop.Features.AiProviders;

public sealed partial class AiToolCallingOrchestrator
{
    public async Task<ProviderConnectionTestResult> TestConnectionAsync(
        TestProviderProfileConnectionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!string.IsNullOrWhiteSpace(request.ProfileId))
        {
            try
            {
                var result = await profileStore.WithDecryptedCredentialAsync(
                    request.ProfileId,
                    async credential =>
                    {
                        var modelId = string.IsNullOrWhiteSpace(request.ModelId)
                            ? credential.ModelId
                            : AiProviderCatalog.ValidateModelId(credential.ProviderKind, request.ModelId);
                        var client = ResolveClient(credential.ProviderKind);
                        var context = new AiProviderExecutionContext(
                            credential.ProviderKind,
                            CredentialCustodyMode.UserDpapi,
                            credential.EndpointBaseUrl,
                            credential.ProfileId,
                            credential.KeyVersion,
                            apiKey: credential.ApiKey);
                        return await client.TestConnectionAsync(context, modelId, cancellationToken).ConfigureAwait(false);
                    },
                    cancellationToken).ConfigureAwait(false);

                await profileStore.RecordTestResultAsync(request.ProfileId, result, cancellationToken).ConfigureAwait(false);
                return result;
            }
            catch (AiProviderValidationException ex)
            {
                return BuildFailedTestResult(
                    request.ProviderKind ?? AiProviderKind.PersonalDeepSeek,
                    request.ModelId ?? AiProviderCatalog.DefaultDeepSeekChatModelId,
                    ex.ErrorCode,
                    ex.Message);
            }
        }

        var kind = request.ProviderKind ?? AiProviderKind.ManagedDeepSeek;
        try
        {
            var modelId = AiProviderCatalog.ValidateModelId(
                kind,
                string.IsNullOrWhiteSpace(request.ModelId) ? AiProviderCatalog.DefaultDeepSeekChatModelId : request.ModelId);
            var client = ResolveClient(kind);

            if (kind == AiProviderKind.ManagedDeepSeek)
            {
                var session = await managedSessions.GetSessionCredentialAsync(cancellationToken).ConfigureAwait(false);
                var context = new AiProviderExecutionContext(
                    AiProviderKind.ManagedDeepSeek,
                    CredentialCustodyMode.ServerCustody,
                    string.Empty,
                    managedSessionToken: session?.SessionToken,
                    hardwareFingerprintHash: session?.HardwareFingerprintHash);
                return await client.TestConnectionAsync(context, modelId, cancellationToken).ConfigureAwait(false);
            }

            var endpoint = AiProviderCatalog.ResolveAndValidateEndpointBaseUrl(kind, request.EndpointBaseUrl);
            var rawKey = AiCredentialProtector.ValidateRawApiKey(request.EphemeralApiKey);
            var personalContext = new AiProviderExecutionContext(
                kind,
                CredentialCustodyMode.UserDpapi,
                endpoint,
                apiKey: rawKey);
            return await client.TestConnectionAsync(personalContext, modelId, cancellationToken).ConfigureAwait(false);
        }
        catch (AiProviderValidationException ex)
        {
            return BuildFailedTestResult(
                kind,
                request.ModelId ?? AiProviderCatalog.DefaultDeepSeekChatModelId,
                ex.ErrorCode,
                ex.Message);
        }
    }

    private async Task<AiOrchestrationResult> ExecuteCoreAsync(
        AiOrchestrationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var stopwatch = Stopwatch.StartNew();

        AiJobProviderSelection pinned;
        try
        {
            pinned = await jobPinRegistry.PinOrVerifyAsync(
                new PinJobProviderRequest(request.JobId, request.ProviderKind, request.ProfileId, request.ModelId),
                cancellationToken).ConfigureAwait(false);
            pinned = await jobPinRegistry.VerifyCurrentProfileKeyAsync(request.JobId, cancellationToken).ConfigureAwait(false);
        }
        catch (AiProviderValidationException ex)
        {
            stopwatch.Stop();
            return BuildFailedOrchestration(
                request.JobId,
                request.ProviderKind,
                request.ProfileId,
                request.ModelId,
                AiProviderCatalog.GetCustodyMode(request.ProviderKind),
                null,
                [],
                new AiTokenUsageSummary(0, 0, 0, 0),
                stopwatch.ElapsedMilliseconds,
                ex.ErrorCode,
                ex.Message);
        }

        // Strict no-fallback dispatch: resolve ONLY the pinned provider client.
        var client = ResolveClient(pinned.ProviderKind);

        if (pinned.CustodyMode == CredentialCustodyMode.ServerCustody)
        {
            var session = await managedSessions.GetSessionCredentialAsync(cancellationToken).ConfigureAwait(false);
            var managedContext = new AiProviderExecutionContext(
                AiProviderKind.ManagedDeepSeek,
                CredentialCustodyMode.ServerCustody,
                string.Empty,
                managedSessionToken: session?.SessionToken,
                hardwareFingerprintHash: session?.HardwareFingerprintHash);
            if (client is ManagedDeepSeekGatewayClient { IsConfigured: true } gateway
                && !string.IsNullOrWhiteSpace(managedContext.ManagedSessionToken)
                && !string.IsNullOrWhiteSpace(managedContext.HardwareFingerprintHash))
            {
                return await RunManagedJobAsync(request, pinned, gateway, managedContext, stopwatch, cancellationToken)
                    .ConfigureAwait(false);
            }

            return await RunToolLoopAsync(request, pinned, client, managedContext, stopwatch, cancellationToken)
                .ConfigureAwait(false);
        }

        return await profileStore.WithDecryptedCredentialAsync(
            pinned.ProfileId!,
            credential =>
            {
                var personalContext = new AiProviderExecutionContext(
                    credential.ProviderKind,
                    CredentialCustodyMode.UserDpapi,
                    credential.EndpointBaseUrl,
                    credential.ProfileId,
                    credential.KeyVersion,
                    apiKey: credential.ApiKey);
                return RunToolLoopAsync(request, pinned, client, personalContext, stopwatch, cancellationToken);
            },
            cancellationToken).ConfigureAwait(false);
    }
}
