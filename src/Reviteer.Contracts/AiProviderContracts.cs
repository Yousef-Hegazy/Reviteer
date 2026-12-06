using System.Text.Json.Serialization;

namespace Reviteer.Contracts;

[JsonConverter(typeof(JsonStringEnumConverter<AiProviderKind>))]
public enum AiProviderKind
{
    ManagedDeepSeek,
    PersonalDeepSeek,
    PersonalOpenAiCompatible
}

[JsonConverter(typeof(JsonStringEnumConverter<CredentialCustodyMode>))]
public enum CredentialCustodyMode
{
    ServerCustody,
    UserDpapi
}

[JsonConverter(typeof(JsonStringEnumConverter<AiMessageRole>))]
public enum AiMessageRole
{
    System,
    User,
    Assistant,
    Tool
}

[JsonConverter(typeof(JsonStringEnumConverter<AiResponseFormatKind>))]
public enum AiResponseFormatKind
{
    Text,
    JsonObject
}

[JsonConverter(typeof(JsonStringEnumConverter<AiProviderErrorCode>))]
public enum AiProviderErrorCode
{
    None,
    InvalidApiKey,
    ToolCallingUnsupported,
    RateLimited,
    QuotaExhausted,
    ManagedProxyUnconfigured,
    ManagedAuthRequired,
    InvalidEndpoint,
    JobProviderPinMismatch,
    Cancelled,
    Timeout,
    NetworkError,
    MalformedResponse,
    ProfileNotFound,
    ValidationError,
    ToolExecutionFailed,
    ToolResultMissing,
    ToolBlocked,
    ToolLoopDetected,
    IncompleteResponse,
    ProviderContentFiltered,
    AttemptLimitReached
}

public sealed record AiModelDescriptor(
    string ModelId,
    string DisplayName,
    bool SupportsToolCalling,
    bool SupportsJsonOutput,
    bool IsDefaultInexpensive,
    int MaxContextTokens,
    int RecommendedMaxOutputTokens);

public sealed record AiProviderDescriptor(
    AiProviderKind ProviderKind,
    string DisplayName,
    CredentialCustodyMode CustodyMode,
    string DefaultEndpointBaseUrl,
    bool RequiresApiKey,
    bool AllowsCustomEndpoint,
    IReadOnlyList<AiModelDescriptor> Models);

public sealed record AiProviderProfileSummary(
    string ProfileId,
    string Name,
    AiProviderKind ProviderKind,
    CredentialCustodyMode CustodyMode,
    string ModelId,
    string EndpointBaseUrl,
    string MaskedApiKey,
    int KeyVersion,
    string CreatedAtUtc,
    string UpdatedAtUtc,
    string? RotatedAtUtc = null,
    string? LastTestedAtUtc = null,
    bool? LastTestSucceeded = null,
    bool? VerifiedToolCalling = null,
    AiProviderErrorCode? LastTestErrorCode = null);

public sealed record SavePersonalProviderProfileRequest(
    string? ProfileId,
    string Name,
    AiProviderKind ProviderKind,
    string ModelId,
    string ApiKey,
    string? EndpointBaseUrl = null);

public sealed record UpdateProviderProfileSelectionRequest(
    string ProfileId,
    string? Name = null,
    string? ModelId = null,
    string? EndpointBaseUrl = null);

public sealed record RotateProviderProfileKeyRequest(
    string ProfileId,
    string NewApiKey);

public sealed record RemoveProviderProfileRequest(string ProfileId);

public sealed record TestProviderProfileConnectionRequest(
    string? ProfileId = null,
    AiProviderKind? ProviderKind = null,
    string? ModelId = null,
    string? EndpointBaseUrl = null,
    string? EphemeralApiKey = null);

public sealed record ProviderConnectionTestResult(
    bool Succeeded,
    AiProviderKind ProviderKind,
    CredentialCustodyMode CustodyMode,
    string ModelId,
    bool VerifiedToolCalling,
    bool VerifiedStructuredJson,
    long LatencyMs,
    AiProviderErrorCode ErrorCode,
    string? Message = null,
    string? TestedAtUtc = null);

public sealed record AiJobProviderSelection(
    string JobId,
    AiProviderKind ProviderKind,
    string? ProfileId,
    string ModelId,
    CredentialCustodyMode CustodyMode,
    int? PinnedKeyVersion = null,
    string? PinnedAtUtc = null);

public sealed record PinJobProviderRequest(
    string JobId,
    AiProviderKind ProviderKind,
    string? ProfileId,
    string ModelId);

public sealed record AiProviderCatalogResponse(
    IReadOnlyList<AiProviderDescriptor> Providers,
    IReadOnlyList<AiProviderProfileSummary> Profiles,
    bool ManagedInferenceConfigured);

public sealed record AiTokenUsageSummary(
    int PromptTokens,
    int CompletionTokens,
    int TotalTokens,
    int CachedPromptTokens = 0);

public sealed record AiExecutionTelemetryRecord(
    string JobId,
    AiProviderKind ProviderKind,
    string? ProfileId,
    string ModelId,
    CredentialCustodyMode CustodyMode,
    AiTokenUsageSummary Usage,
    int ToolCallsExecuted,
    long LatencyMs,
    bool Succeeded,
    AiProviderErrorCode ErrorCode);

public sealed record AccountSignInRequest(
    string Email,
    string Password,
    string? Name = null,
    bool CreateAccount = false);

public sealed record AccountSessionStatus(
    bool SignedIn,
    string? Email,
    string? DisplayName,
    bool Entitled,
    int? RemainingJobs,
    string DeviceHashPrefix,
    string? StatusReason = null);
