using System.Net;
using System.Net.Sockets;
using Reviteer.Contracts;

namespace Reviteer.Desktop.Features.AiProviders;

/// <summary>
/// Authoritative catalog of supported AI providers, default inexpensive models, and HTTPS endpoint validation.
/// </summary>
public static class AiProviderCatalog
{
    public const string DeepSeekBaseUrl = "https://api.deepseek.com";
    public const string DefaultDeepSeekChatModelId = "deepseek-chat";
    public const string DeepSeekReasonerModelId = "deepseek-reasoner";
    public const string ModelEnvironmentVariable = "REVITEER_AI_MODEL";

    /// <summary>
    /// The default chat model. <c>REVITEER_AI_MODEL</c> overrides it (format-checked, otherwise ignored); a model chosen
    /// explicitly in a provider profile still wins. Managed mode takes its model from the gateway (<c>MANAGED_AI_MODEL</c>).
    /// </summary>
    public static string DefaultModelId { get; } = ResolveDefaultModelId(
        Environment.GetEnvironmentVariable(ModelEnvironmentVariable));

    internal static string ResolveDefaultModelId(string? configured)
    {
        var value = configured?.Trim();
        return !string.IsNullOrEmpty(value) && value.Length <= 128 && !value.Any(char.IsControl) &&
            !value.Any(char.IsWhiteSpace)
                ? value
                : DefaultDeepSeekChatModelId;
    }
    public const string DefaultOpenAiCompatibleBaseUrl = "https://api.openai.com/v1";

    private static readonly IReadOnlyList<AiModelDescriptor> DeepSeekModels =
    [
        new(
            ModelId: DefaultDeepSeekChatModelId,
            DisplayName: "DeepSeek Chat (Tool Calling)",
            SupportsToolCalling: true,
            SupportsJsonOutput: true,
            IsDefaultInexpensive: true,
            MaxContextTokens: 128_000,
            RecommendedMaxOutputTokens: 8_192),
        new(
            ModelId: "deepseek-reasoner",
            DisplayName: "DeepSeek Reasoner",
            SupportsToolCalling: true,
            SupportsJsonOutput: true,
            IsDefaultInexpensive: false,
            MaxContextTokens: 128_000,
            RecommendedMaxOutputTokens: 8_192)
    ];

    // The managed gateway serves exactly one configured model and refuses any other model id.
    private static readonly IReadOnlyList<AiModelDescriptor> ManagedModels = [DeepSeekModels[0]];

    private static readonly IReadOnlyList<AiModelDescriptor> OpenAiCompatibleDefaultModels =
    [
        new(
            ModelId: "gpt-4o-mini",
            DisplayName: "OpenAI-Compatible (gpt-4o-mini)",
            SupportsToolCalling: true,
            SupportsJsonOutput: true,
            IsDefaultInexpensive: true,
            MaxContextTokens: 128_000,
            RecommendedMaxOutputTokens: 4_096),
        new(
            ModelId: DefaultDeepSeekChatModelId,
            DisplayName: "DeepSeek-Compatible (deepseek-chat)",
            SupportsToolCalling: true,
            SupportsJsonOutput: true,
            IsDefaultInexpensive: false,
            MaxContextTokens: 128_000,
            RecommendedMaxOutputTokens: 8_192)
    ];

    public static IReadOnlyList<AiProviderDescriptor> GetProviders() =>
    [
        new(
            ProviderKind: AiProviderKind.ManagedDeepSeek,
            DisplayName: "Reviteer Managed DeepSeek",
            CustodyMode: CredentialCustodyMode.ServerCustody,
            DefaultEndpointBaseUrl: string.Empty,
            RequiresApiKey: false,
            AllowsCustomEndpoint: false,
            Models: ManagedModels),
        new(
            ProviderKind: AiProviderKind.PersonalDeepSeek,
            DisplayName: "Personal DeepSeek Key (BYOK)",
            CustodyMode: CredentialCustodyMode.UserDpapi,
            DefaultEndpointBaseUrl: DeepSeekBaseUrl,
            RequiresApiKey: true,
            AllowsCustomEndpoint: false,
            Models: DeepSeekModels),
        new(
            ProviderKind: AiProviderKind.PersonalOpenAiCompatible,
            DisplayName: "Personal OpenAI-Compatible (BYOK)",
            CustodyMode: CredentialCustodyMode.UserDpapi,
            DefaultEndpointBaseUrl: DefaultOpenAiCompatibleBaseUrl,
            RequiresApiKey: true,
            AllowsCustomEndpoint: true,
            Models: OpenAiCompatibleDefaultModels)
    ];

    public static CredentialCustodyMode GetCustodyMode(AiProviderKind kind) =>
        kind == AiProviderKind.ManagedDeepSeek
            ? CredentialCustodyMode.ServerCustody
            : CredentialCustodyMode.UserDpapi;

    public static string ValidateModelId(AiProviderKind kind, string? modelId)
    {
        var trimmed = modelId?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmed) || trimmed.Length > 128)
        {
            throw new AiProviderValidationException(
                AiProviderErrorCode.ValidationError,
                "A valid model identifier (1-128 characters) is required.");
        }

        if (trimmed.Any(char.IsControl) || trimmed.Any(char.IsWhiteSpace))
        {
            throw new AiProviderValidationException(
                AiProviderErrorCode.ValidationError,
                "Model identifier cannot contain whitespace or control characters.");
        }

        if (kind is AiProviderKind.ManagedDeepSeek or AiProviderKind.PersonalDeepSeek)
        {
            var catalog = kind == AiProviderKind.ManagedDeepSeek ? ManagedModels : DeepSeekModels;
            var matched = catalog.FirstOrDefault(m =>
                string.Equals(m.ModelId, trimmed, StringComparison.Ordinal));
            if (matched is null)
            {
                throw new AiProviderValidationException(
                    AiProviderErrorCode.ValidationError,
                    $"Model '{trimmed}' is not in the supported DeepSeek model catalog.");
            }

            return matched.ModelId;
        }

        return trimmed;
    }

    public static string ResolveAndValidateEndpointBaseUrl(
        AiProviderKind kind,
        string? requestedEndpoint,
        bool allowLoopbackForTesting = false)
    {
        if (kind == AiProviderKind.ManagedDeepSeek)
        {
            return string.Empty;
        }

        if (kind == AiProviderKind.PersonalDeepSeek)
        {
            if (string.IsNullOrWhiteSpace(requestedEndpoint))
            {
                return DeepSeekBaseUrl;
            }

            var normalizedDeepSeek = NormalizeHttpsUri(requestedEndpoint, allowLoopbackForTesting);
            if (!string.Equals(normalizedDeepSeek, DeepSeekBaseUrl, StringComparison.OrdinalIgnoreCase))
            {
                throw new AiProviderValidationException(
                    AiProviderErrorCode.InvalidEndpoint,
                    "Personal DeepSeek profiles must target https://api.deepseek.com.");
            }

            return DeepSeekBaseUrl;
        }

        var candidate = string.IsNullOrWhiteSpace(requestedEndpoint)
            ? DefaultOpenAiCompatibleBaseUrl
            : requestedEndpoint;

        return NormalizeHttpsUri(candidate, allowLoopbackForTesting);
    }

    private static string NormalizeHttpsUri(string rawUri, bool allowLoopbackForTesting)
    {
        if (!Uri.TryCreate(rawUri.Trim(), UriKind.Absolute, out var uri))
        {
            throw new AiProviderValidationException(
                AiProviderErrorCode.InvalidEndpoint,
                "Provider endpoint must be a valid absolute HTTPS URL.");
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            throw new AiProviderValidationException(
                AiProviderErrorCode.InvalidEndpoint,
                "Provider endpoint must use HTTPS.");
        }

        if (!string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
        {
            throw new AiProviderValidationException(
                AiProviderErrorCode.InvalidEndpoint,
                "Provider endpoint cannot include embedded credentials, query strings, or fragments.");
        }

        if (!allowLoopbackForTesting && IsBlockedHost(uri.Host))
        {
            throw new AiProviderValidationException(
                AiProviderErrorCode.InvalidEndpoint,
                "Provider endpoint host cannot target loopback, link-local, or private network addresses.");
        }

        var builder = new UriBuilder(uri)
        {
            Path = uri.AbsolutePath.TrimEnd('/')
        };
        return builder.Uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
    }

    private static bool IsBlockedHost(string host)
    {
        if (string.IsNullOrWhiteSpace(host)
            || string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!IPAddress.TryParse(host, out var ip))
        {
            return false;
        }

        return IsBlockedAddress(ip);
    }

    /// <summary>True for loopback, unspecified, link-local, private and CGNAT ranges; IPv4-mapped IPv6 is unmapped first.</summary>
    public static bool IsBlockedAddress(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6)
        {
            ip = ip.MapToIPv4();
        }

        if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any))
        {
            return true;
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            return ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6UniqueLocal;
        }

        var bytes = ip.GetAddressBytes();
        return bytes[0] switch
        {
            0 => true,
            10 => true,
            127 => true,
            169 when bytes[1] == 254 => true,
            172 when bytes[1] >= 16 && bytes[1] <= 31 => true,
            192 when bytes[1] == 168 => true,
            100 when bytes[1] >= 64 && bytes[1] <= 127 => true,
            _ => false
        };
    }
}

public sealed class AiProviderValidationException(AiProviderErrorCode errorCode, string message)
    : InvalidOperationException(message)
{
    public AiProviderErrorCode ErrorCode { get; } = errorCode;
}
