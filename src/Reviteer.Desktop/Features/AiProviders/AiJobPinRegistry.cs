using System.Collections.Concurrent;
using System.Runtime.Versioning;
using Reviteer.Contracts;

namespace Reviteer.Desktop.Features.AiProviders;

/// <summary>
/// Pins (ProviderKind, ProfileId, ModelId, CustodyMode, KeyVersion) to each logical job ID.
/// Prevents silent mid-job switching or fallback; changing selection requires a deliberate restart or handoff.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class AiJobPinRegistry(ProviderProfileStore profileStore, TimeProvider? clock = null) : IDisposable
{
    private readonly ConcurrentDictionary<string, AiJobProviderSelection> pinnedJobs = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly TimeProvider clock = clock ?? TimeProvider.System;

    public AiJobProviderSelection? GetPinnedSelection(string jobId)
    {
        if (string.IsNullOrWhiteSpace(jobId))
        {
            return null;
        }

        return pinnedJobs.TryGetValue(jobId.Trim(), out var existing) ? existing : null;
    }

    public async Task<AiJobProviderSelection> PinOrVerifyAsync(
        PinJobProviderRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.JobId))
        {
            throw new AiProviderValidationException(
                AiProviderErrorCode.ValidationError,
                "A logical jobId is required to pin provider selection.");
        }

        var jobId = request.JobId.Trim();
        var modelId = AiProviderCatalog.ValidateModelId(request.ProviderKind, request.ModelId);
        var custody = AiProviderCatalog.GetCustodyMode(request.ProviderKind);

        string? normalizedProfileId = null;
        int? keyVersion = null;

        if (request.ProviderKind == AiProviderKind.ManagedDeepSeek)
        {
            if (!string.IsNullOrWhiteSpace(request.ProfileId))
            {
                throw new AiProviderValidationException(
                    AiProviderErrorCode.ValidationError,
                    "Managed DeepSeek selection cannot reference a personal profile ID.");
            }
        }
        else
        {
            if (string.IsNullOrWhiteSpace(request.ProfileId))
            {
                throw new AiProviderValidationException(
                    AiProviderErrorCode.ValidationError,
                    "Personal provider selection requires a saved profileId.");
            }

            normalizedProfileId = request.ProfileId.Trim();
            var profile = await profileStore.GetProfileAsync(normalizedProfileId, cancellationToken).ConfigureAwait(false)
                ?? throw new AiProviderValidationException(
                    AiProviderErrorCode.ProfileNotFound,
                    $"Personal provider profile '{normalizedProfileId}' was not found.");

            if (profile.ProviderKind != request.ProviderKind)
            {
                throw new AiProviderValidationException(
                    AiProviderErrorCode.ValidationError,
                    $"Profile '{profile.Name}' belongs to {profile.ProviderKind}, not {request.ProviderKind}.");
            }

            keyVersion = profile.KeyVersion;
        }

        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (pinnedJobs.TryGetValue(jobId, out var existing))
            {
                EnsurePinnedMatches(existing, request.ProviderKind, normalizedProfileId, modelId, custody, keyVersion);
                return existing;
            }

            var pinned = new AiJobProviderSelection(
                JobId: jobId,
                ProviderKind: request.ProviderKind,
                ProfileId: normalizedProfileId,
                ModelId: modelId,
                CustodyMode: custody,
                PinnedKeyVersion: keyVersion,
                PinnedAtUtc: clock.GetUtcNow().UtcDateTime.ToString("O"));

            pinnedJobs[jobId] = pinned;
            return pinned;
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<AiJobProviderSelection> VerifyCurrentProfileKeyAsync(
        string jobId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(jobId) || !pinnedJobs.TryGetValue(jobId.Trim(), out var existing))
        {
            throw new AiProviderValidationException(
                AiProviderErrorCode.ValidationError,
                $"Job '{jobId}' has no pinned provider selection.");
        }

        if (existing.CustodyMode == CredentialCustodyMode.UserDpapi && existing.ProfileId is not null)
        {
            var profile = await profileStore.GetProfileAsync(existing.ProfileId, cancellationToken).ConfigureAwait(false);
            if (profile is null)
            {
                throw new AiProviderValidationException(
                    AiProviderErrorCode.JobProviderPinMismatch,
                    "Pinned personal provider profile was removed; restart or hand off to a new job.");
            }

            if (profile.KeyVersion != existing.PinnedKeyVersion)
            {
                throw new AiProviderValidationException(
                    AiProviderErrorCode.JobProviderPinMismatch,
                    "Pinned personal API key was rotated mid-job; restart or hand off to a new job.");
            }
        }

        return existing;
    }

    public bool ReleaseJobPin(string jobId) =>
        !string.IsNullOrWhiteSpace(jobId) && pinnedJobs.TryRemove(jobId.Trim(), out _);

    public void Dispose() => gate.Dispose();

    private static void EnsurePinnedMatches(
        AiJobProviderSelection existing,
        AiProviderKind requestedProvider,
        string? requestedProfileId,
        string requestedModelId,
        CredentialCustodyMode requestedCustody,
        int? currentKeyVersion)
    {
        if (existing.ProviderKind != requestedProvider
            || existing.CustodyMode != requestedCustody
            || !string.Equals(existing.ProfileId, requestedProfileId, StringComparison.Ordinal)
            || !string.Equals(existing.ModelId, requestedModelId, StringComparison.Ordinal)
            || existing.PinnedKeyVersion != currentKeyVersion)
        {
            throw new AiProviderValidationException(
                AiProviderErrorCode.JobProviderPinMismatch,
                $"Job '{existing.JobId}' is pinned to {existing.ProviderKind} ({existing.ModelId}). Start a new job or hand off to change provider, model, or key.");
        }
    }
}
