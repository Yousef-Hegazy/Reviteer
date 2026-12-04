using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;
using Reviteer.Contracts;

namespace Reviteer.Desktop.Features.AiProviders;

/// <summary>
/// Ephemeral in-memory credential passed strictly inside native host provider calls.
/// Overrides ToString() to prevent accidental secret leakage in diagnostics.
/// </summary>
public sealed class DecryptedProviderCredential(
    string profileId,
    string profileName,
    AiProviderKind providerKind,
    string modelId,
    string endpointBaseUrl,
    string apiKey,
    int keyVersion)
{
    public string ProfileId { get; } = profileId;
    public string ProfileName { get; } = profileName;
    public AiProviderKind ProviderKind { get; } = providerKind;
    public string ModelId { get; } = modelId;
    public string EndpointBaseUrl { get; } = endpointBaseUrl;
    public string ApiKey { get; } = apiKey;
    public int KeyVersion { get; } = keyVersion;

    public override string ToString() =>
        $"DecryptedProviderCredential({ProfileId}, {ProviderKind}, v{KeyVersion}, [REDACTED])";
}

/// <summary>
/// Persists named personal (BYOK) AI provider profiles in LocalApplicationData with current-user DPAPI encryption.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class ProviderProfileStore : IDisposable
{
    private readonly ProviderProfileFilePersistence persistence;
    private readonly TimeProvider clock;
    private readonly bool allowLoopbackForTesting;
    private readonly SemaphoreSlim mutex = new(1, 1);

    public ProviderProfileStore(
        string? storeFilePath = null,
        TimeProvider? clock = null,
        ILogger<ProviderProfileStore>? logger = null,
        bool allowLoopbackForTesting = false)
    {
        var resolvedPath = string.IsNullOrWhiteSpace(storeFilePath)
            ? GetDefaultStoreFilePath()
            : Path.GetFullPath(storeFilePath);
        persistence = new ProviderProfileFilePersistence(resolvedPath, logger);
        this.clock = clock ?? TimeProvider.System;
        this.allowLoopbackForTesting = allowLoopbackForTesting;
    }

    public static string GetDefaultStoreFilePath() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Reviteer",
            "ai-provider-profiles.json");

    public async Task<IReadOnlyList<AiProviderProfileSummary>> ListProfilesAsync(CancellationToken cancellationToken = default)
    {
        await mutex.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var doc = await persistence.ReadDocumentUnsafeAsync(cancellationToken).ConfigureAwait(false);
            return doc.Profiles.Select(ToSummary).OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        }
        finally
        {
            mutex.Release();
        }
    }

    public async Task<AiProviderProfileSummary?> GetProfileAsync(string profileId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(profileId))
        {
            return null;
        }

        await mutex.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var doc = await persistence.ReadDocumentUnsafeAsync(cancellationToken).ConfigureAwait(false);
            var found = doc.Profiles.FirstOrDefault(p => string.Equals(p.ProfileId, profileId.Trim(), StringComparison.Ordinal));
            return found is null ? null : ToSummary(found);
        }
        finally
        {
            mutex.Release();
        }
    }

    public async Task<AiProviderProfileSummary> SavePersonalProfileAsync(
        SavePersonalProviderProfileRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.ProviderKind == AiProviderKind.ManagedDeepSeek)
        {
            throw new AiProviderValidationException(
                AiProviderErrorCode.ValidationError,
                "Managed DeepSeek credentials are server-custodied and cannot be saved as a personal profile.");
        }

        var name = NormalizeProfileName(request.Name);
        var modelId = AiProviderCatalog.ValidateModelId(request.ProviderKind, request.ModelId);
        var endpoint = AiProviderCatalog.ResolveAndValidateEndpointBaseUrl(
            request.ProviderKind,
            request.EndpointBaseUrl,
            allowLoopbackForTesting);
        var protectedKey = AiCredentialProtector.ProtectToBase64(request.ApiKey);
        var maskedKey = AiCredentialProtector.MaskApiKey(request.ApiKey);
        var nowUtc = clock.GetUtcNow().UtcDateTime.ToString("O");

        await mutex.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var doc = await persistence.ReadDocumentUnsafeAsync(cancellationToken).ConfigureAwait(false);
            var targetId = string.IsNullOrWhiteSpace(request.ProfileId) ? Guid.NewGuid().ToString("N") : request.ProfileId.Trim();
            EnsureUniqueName(doc.Profiles, name, targetId);

            var existingIndex = doc.Profiles.FindIndex(p => string.Equals(p.ProfileId, targetId, StringComparison.Ordinal));
            StoredProfileRecord saved;
            if (existingIndex >= 0)
            {
                var existing = doc.Profiles[existingIndex];
                saved = existing with
                {
                    Name = name,
                    ProviderKind = request.ProviderKind,
                    ModelId = modelId,
                    EndpointBaseUrl = endpoint,
                    MaskedApiKey = maskedKey,
                    ProtectedApiKeyBase64 = protectedKey,
                    KeyVersion = existing.KeyVersion + 1,
                    UpdatedAtUtc = nowUtc,
                    RotatedAtUtc = nowUtc,
                    LastTestedAtUtc = null,
                    LastTestSucceeded = null,
                    VerifiedToolCalling = null,
                    LastTestErrorCode = null
                };
                doc.Profiles[existingIndex] = saved;
            }
            else
            {
                saved = new StoredProfileRecord(
                    ProfileId: targetId,
                    Name: name,
                    ProviderKind: request.ProviderKind,
                    ModelId: modelId,
                    EndpointBaseUrl: endpoint,
                    MaskedApiKey: maskedKey,
                    ProtectedApiKeyBase64: protectedKey,
                    KeyVersion: 1,
                    CreatedAtUtc: nowUtc,
                    UpdatedAtUtc: nowUtc);
                doc.Profiles.Add(saved);
            }

            await persistence.WriteDocumentAtomicallyUnsafeAsync(doc, cancellationToken).ConfigureAwait(false);
            return ToSummary(saved);
        }
        finally
        {
            mutex.Release();
        }
    }

    public async Task<AiProviderProfileSummary> UpdateProfileSelectionAsync(
        UpdateProviderProfileSelectionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var targetId = NormalizeProfileId(request.ProfileId);
        var nowUtc = clock.GetUtcNow().UtcDateTime.ToString("O");

        await mutex.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var doc = await persistence.ReadDocumentUnsafeAsync(cancellationToken).ConfigureAwait(false);
            var index = doc.Profiles.FindIndex(p => string.Equals(p.ProfileId, targetId, StringComparison.Ordinal));
            if (index < 0)
            {
                throw new AiProviderValidationException(
                    AiProviderErrorCode.ProfileNotFound,
                    $"Provider profile '{targetId}' was not found.");
            }

            var existing = doc.Profiles[index];
            var nextName = request.Name is null ? existing.Name : NormalizeProfileName(request.Name);
            EnsureUniqueName(doc.Profiles, nextName, targetId);

            var nextModel = request.ModelId is null
                ? existing.ModelId
                : AiProviderCatalog.ValidateModelId(existing.ProviderKind, request.ModelId);
            var nextEndpoint = request.EndpointBaseUrl is null
                ? existing.EndpointBaseUrl
                : AiProviderCatalog.ResolveAndValidateEndpointBaseUrl(
                    existing.ProviderKind,
                    request.EndpointBaseUrl,
                    allowLoopbackForTesting);

            var selectionChanged = !string.Equals(nextModel, existing.ModelId, StringComparison.Ordinal)
                || !string.Equals(nextEndpoint, existing.EndpointBaseUrl, StringComparison.OrdinalIgnoreCase);

            var updated = existing with
            {
                Name = nextName,
                ModelId = nextModel,
                EndpointBaseUrl = nextEndpoint,
                UpdatedAtUtc = nowUtc,
                LastTestedAtUtc = selectionChanged ? null : existing.LastTestedAtUtc,
                LastTestSucceeded = selectionChanged ? null : existing.LastTestSucceeded,
                VerifiedToolCalling = selectionChanged ? null : existing.VerifiedToolCalling,
                LastTestErrorCode = selectionChanged ? null : existing.LastTestErrorCode
            };

            doc.Profiles[index] = updated;
            await persistence.WriteDocumentAtomicallyUnsafeAsync(doc, cancellationToken).ConfigureAwait(false);
            return ToSummary(updated);
        }
        finally
        {
            mutex.Release();
        }
    }

    public async Task<AiProviderProfileSummary> RotateKeyAsync(
        RotateProviderProfileKeyRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var targetId = NormalizeProfileId(request.ProfileId);
        var protectedKey = AiCredentialProtector.ProtectToBase64(request.NewApiKey);
        var maskedKey = AiCredentialProtector.MaskApiKey(request.NewApiKey);
        var nowUtc = clock.GetUtcNow().UtcDateTime.ToString("O");

        await mutex.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var doc = await persistence.ReadDocumentUnsafeAsync(cancellationToken).ConfigureAwait(false);
            var index = doc.Profiles.FindIndex(p => string.Equals(p.ProfileId, targetId, StringComparison.Ordinal));
            if (index < 0)
            {
                throw new AiProviderValidationException(
                    AiProviderErrorCode.ProfileNotFound,
                    $"Provider profile '{targetId}' was not found.");
            }

            var existing = doc.Profiles[index];
            var updated = existing with
            {
                MaskedApiKey = maskedKey,
                ProtectedApiKeyBase64 = protectedKey,
                KeyVersion = existing.KeyVersion + 1,
                UpdatedAtUtc = nowUtc,
                RotatedAtUtc = nowUtc,
                LastTestedAtUtc = null,
                LastTestSucceeded = null,
                VerifiedToolCalling = null,
                LastTestErrorCode = null
            };

            doc.Profiles[index] = updated;
            await persistence.WriteDocumentAtomicallyUnsafeAsync(doc, cancellationToken).ConfigureAwait(false);
            return ToSummary(updated);
        }
        finally
        {
            mutex.Release();
        }
    }

    public async Task RemoveProfileAsync(string profileId, CancellationToken cancellationToken = default)
    {
        var targetId = NormalizeProfileId(profileId);
        await mutex.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var doc = await persistence.ReadDocumentUnsafeAsync(cancellationToken).ConfigureAwait(false);
            var removed = doc.Profiles.RemoveAll(p => string.Equals(p.ProfileId, targetId, StringComparison.Ordinal));
            if (removed == 0)
            {
                throw new AiProviderValidationException(
                    AiProviderErrorCode.ProfileNotFound,
                    $"Provider profile '{targetId}' was not found.");
            }

            await persistence.WriteDocumentAtomicallyUnsafeAsync(doc, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            mutex.Release();
        }
    }

    public async Task RecordTestResultAsync(
        string profileId,
        ProviderConnectionTestResult result,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(result);
        var targetId = NormalizeProfileId(profileId);
        var testedAt = result.TestedAtUtc ?? clock.GetUtcNow().UtcDateTime.ToString("O");

        await mutex.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var doc = await persistence.ReadDocumentUnsafeAsync(cancellationToken).ConfigureAwait(false);
            var index = doc.Profiles.FindIndex(p => string.Equals(p.ProfileId, targetId, StringComparison.Ordinal));
            if (index < 0)
            {
                return;
            }

            doc.Profiles[index] = doc.Profiles[index] with
            {
                LastTestedAtUtc = testedAt,
                LastTestSucceeded = result.Succeeded,
                VerifiedToolCalling = result.VerifiedToolCalling,
                LastTestErrorCode = result.ErrorCode == AiProviderErrorCode.None ? null : result.ErrorCode
            };
            await persistence.WriteDocumentAtomicallyUnsafeAsync(doc, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            mutex.Release();
        }
    }

    public async Task<T> WithDecryptedCredentialAsync<T>(
        string profileId,
        Func<DecryptedProviderCredential, Task<T>> callback,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(callback);
        var targetId = NormalizeProfileId(profileId);
        StoredProfileRecord record;

        await mutex.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var doc = await persistence.ReadDocumentUnsafeAsync(cancellationToken).ConfigureAwait(false);
            record = doc.Profiles.FirstOrDefault(p => string.Equals(p.ProfileId, targetId, StringComparison.Ordinal))
                ?? throw new AiProviderValidationException(
                    AiProviderErrorCode.ProfileNotFound,
                    $"Provider profile '{targetId}' was not found.");
        }
        finally
        {
            mutex.Release();
        }

        var rawKey = AiCredentialProtector.UnprotectFromBase64(record.ProtectedApiKeyBase64);
        var credential = new DecryptedProviderCredential(
            record.ProfileId,
            record.Name,
            record.ProviderKind,
            record.ModelId,
            record.EndpointBaseUrl,
            rawKey,
            record.KeyVersion);
        return await callback(credential).ConfigureAwait(false);
    }

    public void Dispose() => mutex.Dispose();

    private static AiProviderProfileSummary ToSummary(StoredProfileRecord record) =>
        new(
            ProfileId: record.ProfileId,
            Name: record.Name,
            ProviderKind: record.ProviderKind,
            CustodyMode: AiProviderCatalog.GetCustodyMode(record.ProviderKind),
            ModelId: record.ModelId,
            EndpointBaseUrl: record.EndpointBaseUrl,
            MaskedApiKey: record.MaskedApiKey,
            KeyVersion: record.KeyVersion,
            CreatedAtUtc: record.CreatedAtUtc,
            UpdatedAtUtc: record.UpdatedAtUtc,
            RotatedAtUtc: record.RotatedAtUtc,
            LastTestedAtUtc: record.LastTestedAtUtc,
            LastTestSucceeded: record.LastTestSucceeded,
            VerifiedToolCalling: record.VerifiedToolCalling,
            LastTestErrorCode: record.LastTestErrorCode);

    private static string NormalizeProfileId(string? profileId)
    {
        var trimmed = profileId?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            throw new AiProviderValidationException(
                AiProviderErrorCode.ValidationError,
                "Profile identifier is required.");
        }

        return trimmed;
    }

    private static string NormalizeProfileName(string? name)
    {
        var trimmed = name?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmed) || trimmed.Length > 64)
        {
            throw new AiProviderValidationException(
                AiProviderErrorCode.ValidationError,
                "Profile name must be between 1 and 64 characters.");
        }

        if (trimmed.Any(char.IsControl))
        {
            throw new AiProviderValidationException(
                AiProviderErrorCode.ValidationError,
                "Profile name cannot contain control characters.");
        }

        return trimmed;
    }

    private static void EnsureUniqueName(IEnumerable<StoredProfileRecord> profiles, string name, string targetProfileId)
    {
        var duplicate = profiles.Any(p =>
            !string.Equals(p.ProfileId, targetProfileId, StringComparison.Ordinal)
            && string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        if (duplicate)
        {
            throw new AiProviderValidationException(
                AiProviderErrorCode.ValidationError,
                $"A personal provider profile named '{name}' already exists.");
        }
    }
}
