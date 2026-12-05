using System.Globalization;
using System.Text.Json;
using Reviteer.Contracts;

namespace Reviteer.Desktop.Features.AiProviders;

public sealed record AiToolDefinition(
    string Name,
    string Description,
    JsonElement ParametersSchema);

public sealed record AiToolCall(
    string CallId,
    string ToolName,
    string ArgumentsJson);

public sealed record AiChatMessage(
    AiMessageRole Role,
    string? Content = null,
    IReadOnlyList<AiToolCall>? ToolCalls = null,
    string? ToolCallId = null,
    string? ToolName = null);

public sealed record AiChatCompletionRequest(
    string JobId,
    string ModelId,
    IReadOnlyList<AiChatMessage> Messages,
    IReadOnlyList<AiToolDefinition>? Tools = null,
    AiResponseFormatKind ResponseFormat = AiResponseFormatKind.Text,
    int MaxOutputTokens = 2048,
    double Temperature = 0.0,
    string? ToolChoice = null,
    string? AttemptId = null);

public sealed record AiChatCompletionResult(
    bool Succeeded,
    AiChatMessage? Message,
    string FinishReason,
    AiTokenUsageSummary Usage,
    AiProviderErrorCode ErrorCode = AiProviderErrorCode.None,
    string? ErrorMessage = null,
    string? ResolvedModelId = null,
    long LatencyMs = 0);

/// <summary>
/// Execution context resolved in native host memory immediately before outbound provider dispatch.
/// Overrides ToString() so secrets are never serialized into logs or traces.
/// </summary>
public sealed class AiProviderExecutionContext(
    AiProviderKind providerKind,
    CredentialCustodyMode custodyMode,
    string endpointBaseUrl,
    string? profileId = null,
    int? keyVersion = null,
    string? apiKey = null,
    string? managedSessionToken = null,
    string? hardwareFingerprintHash = null)
{
    public AiProviderKind ProviderKind { get; } = providerKind;
    public CredentialCustodyMode CustodyMode { get; } = custodyMode;
    public string EndpointBaseUrl { get; } = endpointBaseUrl;
    public string? ProfileId { get; } = profileId;
    public int? KeyVersion { get; } = keyVersion;
    public string? ApiKey { get; } = apiKey;
    public string? ManagedSessionToken { get; } = managedSessionToken;
    public string? HardwareFingerprintHash { get; } = hardwareFingerprintHash;

    public override string ToString() =>
        $"AiProviderExecutionContext({ProviderKind}, {CustodyMode}, profile={ProfileId ?? "managed"}, v={KeyVersion?.ToString(CultureInfo.InvariantCulture) ?? "-"})";
}

/// <summary>
/// Provider-neutral chat &amp; tool-calling client strategy.
/// </summary>
public interface IAiProviderClient
{
    bool CanHandle(AiProviderKind providerKind);

    Task<AiChatCompletionResult> CompleteAsync(
        AiChatCompletionRequest request,
        AiProviderExecutionContext context,
        CancellationToken cancellationToken);

    Task<ProviderConnectionTestResult> TestConnectionAsync(
        AiProviderExecutionContext context,
        string modelId,
        CancellationToken cancellationToken);
}
