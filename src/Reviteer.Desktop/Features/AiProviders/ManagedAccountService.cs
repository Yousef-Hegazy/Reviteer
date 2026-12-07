using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using Reviteer.Contracts;
using Reviteer.Desktop.Features.Health;

namespace Reviteer.Desktop.Features.AiProviders;

[SupportedOSPlatform("windows")]
public sealed class ManagedAccountService : IDisposable
{
    private const string DeviceSalt = "reviteer-device-v1:";
    // Mirrors the gateway's better-auth session lifetime (1 hour, refresh disabled). Only used when the server
    // session cannot be inspected right after sign-in; the server-reported expiry always takes precedence.
    private static readonly TimeSpan FallbackSessionLifetime = TimeSpan.FromHours(1);
    private const int SignInAttempts = 3;
    private static readonly TimeSpan SignInRetryDelay = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan RevocationTimeout = TimeSpan.FromSeconds(5);

    private readonly ManagedAiGatewayOptions options;
    private readonly DefaultManagedSessionCredentialProvider sessionProvider;
    private readonly HttpClient httpClient;
    private readonly string deviceHash;
    private readonly string deviceHashPrefix;

    private readonly ManagedDeviceKeyStore deviceKeys;
    private string? enrollmentIssue;
    private bool enrollmentAttempted;
    private string? cachedEmail;
    private string? cachedDisplayName;

    public ManagedAccountService(
        ManagedAiGatewayOptions options,
        DefaultManagedSessionCredentialProvider sessionProvider,
        HttpMessageHandler? messageHandler = null,
        ManagedDeviceKeyStore? deviceKeyStore = null)
    {
        deviceKeys = deviceKeyStore ?? ManagedDeviceKeyStore.Default;
        this.options = options ?? throw new ArgumentNullException(nameof(options));
        this.sessionProvider = sessionProvider ?? throw new ArgumentNullException(nameof(sessionProvider));
        httpClient = messageHandler is null
            ? new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(30) }
            : new HttpClient(messageHandler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(30) };
        deviceHash = ComputeDeviceHash();
        deviceHashPrefix = deviceHash[..12];
    }

    public async Task<AccountSessionStatus> GetStatusAsync(CancellationToken cancellationToken)
    {
        if (!ManagedDeepSeekGatewayClient.IsAllowedGatewayUrl(options.ProxyBaseUrl))
        {
            return new AccountSessionStatus(
                SignedIn: false,
                Email: null,
                DisplayName: null,
                Entitled: false,
                RemainingJobs: null,
                DeviceHashPrefix: deviceHashPrefix,
                StatusReason: "Managed AI gateway is not configured.");
        }

        var credential = await sessionProvider.GetSessionCredentialAsync(cancellationToken).ConfigureAwait(false);
        if (credential is null)
        {
            return SignedOutStatus();
        }

        cachedEmail ??= credential.Email;
        cachedDisplayName ??= credential.DisplayName;

        // A session that predates enrollment (or was entitled later) enrolls once per app run.
        if (!enrollmentAttempted)
        {
            enrollmentAttempted = true;
            enrollmentIssue = await deviceKeys.EnrollAsync(
                httpClient, new Uri(options.ProxyBaseUrl!, UriKind.Absolute), credential.SessionToken,
                credential.HardwareFingerprintHash, cachedEmail ?? "", cancellationToken).ConfigureAwait(false);
        }

        return await QueryStatusWithTokenAsync(credential.SessionToken, credential.HardwareFingerprintHash, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<AccountSessionStatus> SignInAsync(AccountSignInRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!ManagedDeepSeekGatewayClient.IsAllowedGatewayUrl(options.ProxyBaseUrl))
        {
            throw new InvalidOperationException("Managed AI gateway is not configured.");
        }

        var email = request.Email?.Trim();
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(request.Password))
        {
            throw new ArgumentException("Email and password are required.");
        }

        var baseUri = new Uri(options.ProxyBaseUrl!, UriKind.Absolute);
        var route = request.CreateAccount ? "/api/auth/sign-up/email" : "/api/auth/sign-in/email";
        var endpoint = new Uri(baseUri, route);

        // The serverless gateway/DB can be cold on the first call: retry on a timeout, network error or 5xx.
        HttpResponseMessage? response = null;
        string body = "";
        for (var attempt = 1; attempt <= SignInAttempts; attempt++)
        {
            using var httpRequest = new HttpRequestMessage(HttpMethod.Post, endpoint);
            httpRequest.Headers.TryAddWithoutValidation("Origin", baseUri.GetLeftPart(UriPartial.Authority));
            httpRequest.Content = request.CreateAccount
                ? JsonContent.Create(new { email, password = request.Password, name = string.IsNullOrWhiteSpace(request.Name) ? email : request.Name.Trim() })
                : JsonContent.Create(new { email, password = request.Password });
            response?.Dispose();
            response = null;
            try
            {
                response = await httpClient.SendAsync(httpRequest, cancellationToken).ConfigureAwait(false);
                body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException
                || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
            {
                if (attempt == SignInAttempts)
                {
                    throw new InvalidOperationException("The account service did not respond. It may still be starting; try again.", ex);
                }

                await Task.Delay(SignInRetryDelay, cancellationToken).ConfigureAwait(false);
                continue;
            }

            if ((int)response.StatusCode < 500 || attempt == SignInAttempts) break;
            await Task.Delay(SignInRetryDelay, cancellationToken).ConfigureAwait(false);
        }

        using var finalResponse = response!;
        if (!finalResponse.IsSuccessStatusCode)
        {
            var reason = ExtractAuthError(body) ?? $"Authentication failed ({(int)finalResponse.StatusCode}).";
            throw new InvalidOperationException(reason);
        }

        var token = ExtractBearerToken(finalResponse, body);
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new InvalidOperationException("Authentication succeeded but no session token was returned.");
        }
        // The gateway only accepts the signed bearer token from the set-auth-token header ("<token>.<signature>").
        // The body's raw token would be saved, rejected with 401 on the next call and then silently wiped.
        if (!token.Contains('.', StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "The account service did not return a signed session token (set-auth-token header missing), so the AI gateway would reject it.");
        }

        ExtractUserProfile(body, email);
        var expiresAtUtc = await FetchServerSessionExpiryAsync(token, cancellationToken).ConfigureAwait(false)
            ?? DateTimeOffset.UtcNow.Add(FallbackSessionLifetime);
        await sessionProvider.SaveSessionAsync(
            token,
            deviceHash,
            expiresAtUtc,
            cancellationToken,
            cachedEmail,
            cachedDisplayName).ConfigureAwait(false);

        enrollmentAttempted = true;
        enrollmentIssue = await deviceKeys.EnrollAsync(
            httpClient, baseUri, token, deviceHash, cachedEmail ?? email, cancellationToken).ConfigureAwait(false);

        var status = await QueryStatusWithTokenAsync(token, deviceHash, cancellationToken).ConfigureAwait(false);
        if (!status.SignedIn)
        {
            // Report it as a failed sign-in so the UI shows why and keeps what the user typed.
            throw new InvalidOperationException(
                $"Signed in, but the AI gateway rejected the new session: {status.StatusReason ?? "unknown reason"}");
        }
        return status;
    }

    public async Task<AccountSessionStatus> SignOutAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var credential = await sessionProvider.GetSessionCredentialAsync(cancellationToken).ConfigureAwait(false);
        if (credential is not null && ManagedDeepSeekGatewayClient.IsAllowedGatewayUrl(options.ProxyBaseUrl))
            await RevokeServerSessionAsync(credential.SessionToken, cancellationToken).ConfigureAwait(false);

        sessionProvider.ClearSession();
        cachedEmail = null;
        cachedDisplayName = null;
        return SignedOutStatus();
    }

    /// <summary>Reads the server-side session expiry so the local session never outlives the server session.</summary>
    private async Task<DateTimeOffset?> FetchServerSessionExpiryAsync(string token, CancellationToken cancellationToken)
    {
        var baseUri = new Uri(options.ProxyBaseUrl!, UriKind.Absolute);
        using var httpRequest = new HttpRequestMessage(HttpMethod.Get, new Uri(baseUri, "/api/auth/get-session"));
        httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        httpRequest.Headers.TryAddWithoutValidation("Origin", baseUri.GetLeftPart(UriPartial.Authority));

        try
        {
            using var response = await httpClient.SendAsync(httpRequest, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return null;

            var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("session", out var session)
                && session.ValueKind == JsonValueKind.Object
                && session.TryGetProperty("expiresAt", out var expiresAt)
                && expiresAt.ValueKind == JsonValueKind.String
                && DateTimeOffset.TryParse(expiresAt.GetString(), CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal, out var parsed))
            {
                return parsed.ToUniversalTime();
            }

            return null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return null;
        }
    }

    /// <summary>Best-effort server-side revocation; local sign-out proceeds even if the gateway is unreachable.</summary>
    private async Task RevokeServerSessionAsync(string token, CancellationToken cancellationToken)
    {
        var baseUri = new Uri(options.ProxyBaseUrl!, UriKind.Absolute);
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, new Uri(baseUri, "/api/auth/sign-out"));
        httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        httpRequest.Headers.TryAddWithoutValidation("Origin", baseUri.GetLeftPart(UriPartial.Authority));
        httpRequest.Content = new StringContent("{}", Encoding.UTF8, "application/json");

        using var bounded = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        bounded.CancelAfter(RevocationTimeout);
        try
        {
            using var response = await httpClient.SendAsync(httpRequest, bounded.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            // Ignored by design: the local token is cleared regardless.
        }
    }

    private async Task<AccountSessionStatus> QueryStatusWithTokenAsync(
        string token,
        string activeDeviceHash,
        CancellationToken cancellationToken)
    {
        var baseUri = new Uri(options.ProxyBaseUrl!, UriKind.Absolute);
        var endpoint = new Uri(baseUri, "/v1/ai/status");

        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, endpoint);
        httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        httpRequest.Headers.TryAddWithoutValidation("X-Reviteer-Device-Hash", activeDeviceHash);
        httpRequest.Content = new StringContent("{}", Encoding.UTF8, "application/json");

        try
        {
            await deviceKeys.ApplyProofAsync(httpRequest, activeDeviceHash, "status", cancellationToken).ConfigureAwait(false);
            using var response = await httpClient.SendAsync(httpRequest, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                var rejection = ExtractAuthError(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
                sessionProvider.ClearSession();
                cachedEmail = null;
                cachedDisplayName = null;
                return SignedOutStatus(rejection is null
                    ? "Session expired. Please sign in again."
                    : $"Session rejected by the AI gateway ({rejection}). Please sign in again.");
            }

            if (!response.IsSuccessStatusCode)
            {
                return new AccountSessionStatus(
                    SignedIn: true,
                    Email: cachedEmail,
                    DisplayName: cachedDisplayName,
                    Entitled: false,
                    RemainingJobs: null,
                    DeviceHashPrefix: deviceHashPrefix,
                    StatusReason: $"Unable to verify entitlement ({(int)response.StatusCode}).");
            }

            var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var entitled = root.TryGetProperty("entitled", out var entProp) && entProp.ValueKind == JsonValueKind.True;
            int? remainingJobs = root.TryGetProperty("remainingJobs", out var remProp) && remProp.TryGetInt32(out var rem)
                ? rem
                : null;

            return new AccountSessionStatus(
                SignedIn: true,
                Email: cachedEmail,
                DisplayName: cachedDisplayName,
                Entitled: entitled,
                RemainingJobs: remainingJobs,
                DeviceHashPrefix: deviceHashPrefix,
                StatusReason: entitled
                    ? null
                    : enrollmentIssue ?? "No active Managed AI plan for this PC. Ask an admin to enable your account or upgrade your plan.");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return new AccountSessionStatus(
                SignedIn: true,
                Email: cachedEmail,
                DisplayName: cachedDisplayName,
                Entitled: false,
                RemainingJobs: null,
                DeviceHashPrefix: deviceHashPrefix,
                StatusReason: "Gateway unreachable.");
        }
    }

    private AccountSessionStatus SignedOutStatus(string? reason = null) =>
        new(
            SignedIn: false,
            Email: null,
            DisplayName: null,
            Entitled: false,
            RemainingJobs: null,
            DeviceHashPrefix: deviceHashPrefix,
            StatusReason: reason);

    private void ExtractUserProfile(string body, string fallbackEmail)
    {
        cachedEmail = fallbackEmail;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("user", out var user) && user.ValueKind == JsonValueKind.Object)
            {
                if (user.TryGetProperty("email", out var emailProp) && emailProp.ValueKind == JsonValueKind.String)
                    cachedEmail = emailProp.GetString() ?? fallbackEmail;
                if (user.TryGetProperty("name", out var nameProp) && nameProp.ValueKind == JsonValueKind.String)
                    cachedDisplayName = nameProp.GetString();
            }
        }
        catch (JsonException)
        {
        }
    }

    private static string? ExtractBearerToken(HttpResponseMessage response, string body)
    {
        if (response.Headers.TryGetValues("set-auth-token", out var headerValues))
        {
            var headerToken = headerValues.FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(headerToken))
                return headerToken.Trim();
        }

        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("token", out var tokenProp) && tokenProp.ValueKind == JsonValueKind.String)
                return tokenProp.GetString()?.Trim();
        }
        catch (JsonException)
        {
        }

        return null;
    }

    private static string? ExtractAuthError(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("message", out var msg) && msg.ValueKind == JsonValueKind.String)
                return msg.GetString();
            if (doc.RootElement.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.String)
                return err.GetString();
            if (doc.RootElement.TryGetProperty("reason", out var reason) && reason.ValueKind == JsonValueKind.String)
                return reason.GetString();
        }
        catch (JsonException)
        {
        }

        return null;
    }

    public static string ComputeDeviceHash()
    {
        string? machineGuid = null;
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
            machineGuid = key?.GetValue("MachineGuid") as string;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
        }

        var raw = $"{DeviceSalt}{machineGuid ?? "unknown-guid"}:{Environment.MachineName}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
        return Convert.ToHexStringLower(hash);
    }

    public void Dispose() => httpClient.Dispose();
}

[SupportedOSPlatform("windows")]
public sealed class AuthStatusHandler(ManagedAccountService accountService) : IIpcRequestHandler
{
    public string Method => "auth.status";

    public async Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        var status = await accountService.GetStatusAsync(cancellationToken).ConfigureAwait(false);
        return new IpcResponseEnvelope(
            request.Id,
            true,
            JsonSerializer.Serialize(status, ReviteerJsonContext.Default.AccountSessionStatus));
    }
}

[SupportedOSPlatform("windows")]
public sealed class AuthSignInHandler(ManagedAccountService accountService) : IOrderedIpcRequestHandler
{
    public string Method => "auth.signIn";

    public async Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.Deserialize(
            request.PayloadJson ?? "null",
            ReviteerJsonContext.Default.AccountSignInRequest)
            ?? throw new JsonException("Sign-in payload is required.");

        try
        {
            var status = await accountService.SignInAsync(payload, cancellationToken).ConfigureAwait(false);
            return new IpcResponseEnvelope(
                request.Id,
                true,
                JsonSerializer.Serialize(status, ReviteerJsonContext.Default.AccountSessionStatus));
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or HttpRequestException)
        {
            return new IpcResponseEnvelope(request.Id, false, Error: ex.Message);
        }
    }
}

[SupportedOSPlatform("windows")]
public sealed class AuthSignOutHandler(ManagedAccountService accountService) : IOrderedIpcRequestHandler
{
    public string Method => "auth.signOut";

    public async Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        var status = await accountService.SignOutAsync(cancellationToken).ConfigureAwait(false);
        return new IpcResponseEnvelope(
            request.Id,
            true,
            JsonSerializer.Serialize(status, ReviteerJsonContext.Default.AccountSessionStatus));
    }
}
