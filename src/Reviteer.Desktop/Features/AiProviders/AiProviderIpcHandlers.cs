using System.Runtime.Versioning;
using System.Text.Json;
using Reviteer.Contracts;
using Reviteer.Desktop.Features.Health;

namespace Reviteer.Desktop.Features.AiProviders;

[SupportedOSPlatform("windows")]
public sealed class GetAiProviderCatalogHandler(
    ProviderProfileStore profileStore,
    IEnumerable<IAiProviderClient> clients) : IIpcRequestHandler
{
    public string Method => "ai.providers.catalog";

    public async Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        var profiles = await profileStore.ListProfilesAsync(cancellationToken).ConfigureAwait(false);
        var managedConfigured = clients.OfType<ManagedDeepSeekGatewayClient>().Any(c => c.IsConfigured);
        var response = new AiProviderCatalogResponse(
            Providers: AiProviderCatalog.GetProviders(),
            Profiles: profiles,
            ManagedInferenceConfigured: managedConfigured);

        return new IpcResponseEnvelope(
            request.Id,
            true,
            JsonSerializer.Serialize(response, ReviteerJsonContext.Default.AiProviderCatalogResponse));
    }
}

[SupportedOSPlatform("windows")]
public sealed class SavePersonalProviderProfileHandler(ProviderProfileStore profileStore) : IOrderedIpcRequestHandler
{
    public string Method => "ai.profiles.save";

    public async Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.Deserialize(
            request.PayloadJson ?? "null",
            ReviteerJsonContext.Default.SavePersonalProviderProfileRequest)
            ?? throw new JsonException("Personal provider profile payload is required.");

        try
        {
            var saved = await profileStore.SavePersonalProfileAsync(payload, cancellationToken).ConfigureAwait(false);
            return new IpcResponseEnvelope(
                request.Id,
                true,
                JsonSerializer.Serialize(saved, ReviteerJsonContext.Default.AiProviderProfileSummary));
        }
        catch (AiProviderValidationException ex)
        {
            return new IpcResponseEnvelope(request.Id, false, Error: AiCredentialProtector.Redact(ex.Message, payload.ApiKey));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new IpcResponseEnvelope(request.Id, false, Error: AiCredentialProtector.Redact(ex.Message, payload.ApiKey));
        }
    }
}

[SupportedOSPlatform("windows")]
public sealed class UpdateProviderProfileSelectionHandler(ProviderProfileStore profileStore) : IOrderedIpcRequestHandler
{
    public string Method => "ai.profiles.updateSelection";

    public async Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.Deserialize(
            request.PayloadJson ?? "null",
            ReviteerJsonContext.Default.UpdateProviderProfileSelectionRequest)
            ?? throw new JsonException("Profile selection update payload is required.");

        var updated = await profileStore.UpdateProfileSelectionAsync(payload, cancellationToken).ConfigureAwait(false);
        return new IpcResponseEnvelope(
            request.Id,
            true,
            JsonSerializer.Serialize(updated, ReviteerJsonContext.Default.AiProviderProfileSummary));
    }
}

[SupportedOSPlatform("windows")]
public sealed class RotateProviderProfileKeyHandler(ProviderProfileStore profileStore) : IOrderedIpcRequestHandler
{
    public string Method => "ai.profiles.rotateKey";

    public async Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.Deserialize(
            request.PayloadJson ?? "null",
            ReviteerJsonContext.Default.RotateProviderProfileKeyRequest)
            ?? throw new JsonException("Key rotation payload is required.");

        try
        {
            var rotated = await profileStore.RotateKeyAsync(payload, cancellationToken).ConfigureAwait(false);
            return new IpcResponseEnvelope(
                request.Id,
                true,
                JsonSerializer.Serialize(rotated, ReviteerJsonContext.Default.AiProviderProfileSummary));
        }
        catch (AiProviderValidationException ex)
        {
            return new IpcResponseEnvelope(request.Id, false, Error: AiCredentialProtector.Redact(ex.Message, payload.NewApiKey));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new IpcResponseEnvelope(request.Id, false, Error: AiCredentialProtector.Redact(ex.Message, payload.NewApiKey));
        }
    }
}

[SupportedOSPlatform("windows")]
public sealed class RemoveProviderProfileHandler(ProviderProfileStore profileStore) : IOrderedIpcRequestHandler
{
    public string Method => "ai.profiles.remove";

    public async Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.Deserialize(
            request.PayloadJson ?? "null",
            ReviteerJsonContext.Default.RemoveProviderProfileRequest)
            ?? throw new JsonException("Profile removal payload is required.");

        await profileStore.RemoveProfileAsync(payload.ProfileId, cancellationToken).ConfigureAwait(false);
        return new IpcResponseEnvelope(request.Id, true, "{\"removed\":true}");
    }
}

[SupportedOSPlatform("windows")]
public sealed class TestProviderProfileConnectionHandler(AiToolCallingOrchestrator orchestrator) : IIpcRequestHandler
{
    public string Method => "ai.profiles.testConnection";

    public async Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.Deserialize(
            request.PayloadJson ?? "null",
            ReviteerJsonContext.Default.TestProviderProfileConnectionRequest)
            ?? throw new JsonException("Connection test payload is required.");

        var result = await orchestrator.TestConnectionAsync(payload, cancellationToken).ConfigureAwait(false);
        return new IpcResponseEnvelope(
            request.Id,
            true,
            JsonSerializer.Serialize(result, ReviteerJsonContext.Default.ProviderConnectionTestResult));
    }
}

[SupportedOSPlatform("windows")]
public sealed class PinJobProviderHandler(AiJobPinRegistry jobPinRegistry) : IOrderedIpcRequestHandler
{
    public string Method => "ai.jobs.pinProvider";

    public async Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.Deserialize(
            request.PayloadJson ?? "null",
            ReviteerJsonContext.Default.PinJobProviderRequest)
            ?? throw new JsonException("Job provider pin payload is required.");

        var pinned = await jobPinRegistry.PinOrVerifyAsync(payload, cancellationToken).ConfigureAwait(false);
        return new IpcResponseEnvelope(
            request.Id,
            true,
            JsonSerializer.Serialize(pinned, ReviteerJsonContext.Default.AiJobProviderSelection));
    }
}
