using Reviteer.Contracts;
using Reviteer.Desktop.Features.RevitIpc;

namespace Reviteer.Desktop.Features.ScopedMcp;

public interface IRevitReadinessService
{
    Task<McpRevitReadinessResult> CheckAsync(CancellationToken cancellationToken = default);
}

public sealed class RevitReadinessService(
    IRevitIpcClient bridge,
    RevitAvailabilityDetector detector) : IRevitReadinessService
{
    private static readonly TimeSpan PingTimeout = TimeSpan.FromMilliseconds(1500);
    private static readonly HashSet<string> SupportedRevitYears = new(["2025", "2026", "2027"], StringComparer.Ordinal);

    public async Task<McpRevitReadinessResult> CheckAsync(CancellationToken cancellationToken = default)
    {
        var checkedAt = DateTimeOffset.UtcNow.ToString("O");
        PongResponse? pong = null;
        string? pingFailure = null;

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(PingTimeout);
            pong = await bridge.PingAsync(checkedAt, timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (
            ex is OperationCanceledException or TimeoutException or IOException or UnauthorizedAccessException or RevitIpcException)
        {
            pingFailure = ex.Message;
        }

        var availability = await detector.InspectAsync(cancellationToken).ConfigureAwait(false);
        var blockingReasons = new List<string>();

        var connected = pong is not null && string.Equals(pong.Status, "ok", StringComparison.OrdinalIgnoreCase);
        if (!connected)
        {
            blockingReasons.Add(string.IsNullOrWhiteSpace(pingFailure)
                ? $"RevitBridge is not connected ({availability.State})."
                : $"RevitBridge ping failed ({availability.State}): {ScopedMcpInputGuard.RedactPaths(pingFailure)}");
        }

        var revitVersion = NormalizeRevitYear(pong?.RevitVersion) ?? NormalizeRevitYear(availability.PreferredVersion);
        if (connected && pong?.RevitVersion is not null && !IsSupportedRevitVersion(pong.RevitVersion))
        {
            blockingReasons.Add($"Unsupported Revit version '{pong.RevitVersion}'. Supported versions: 2025, 2026, 2027.");
        }

        var protocolVersion = pong?.ProtocolVersion;
        if (connected && !IsCompatibleProtocol(protocolVersion))
        {
            blockingReasons.Add($"Incompatible RevitBridge protocol '{protocolVersion}'. Expected major version 1.");
        }

        var capabilities = pong?.Capabilities?.ToArray() ?? [];
        var supportsBuild = connected && (capabilities.Length == 0
            ? string.Equals(pong?.Status, "ok", StringComparison.OrdinalIgnoreCase)
            : capabilities.Contains("buildModel", StringComparer.OrdinalIgnoreCase));
        var supportsOpenDocument = connected && (capabilities.Length == 0
            ? string.Equals(pong?.Status, "ok", StringComparison.OrdinalIgnoreCase)
            : capabilities.Contains("openDocument", StringComparer.OrdinalIgnoreCase));

        if (connected && !supportsBuild)
        {
            blockingReasons.Add("Connected RevitBridge does not advertise required 'buildModel' capability.");
        }

        var state = connected
            ? (blockingReasons.Count == 0 ? "ready" : "incompatible")
            : availability.State;

        return new McpRevitReadinessResult(
            Ready: connected && blockingReasons.Count == 0,
            Connected: connected,
            State: state,
            RevitVersion: revitVersion,
            BridgeVersion: pong?.Version,
            ProtocolVersion: protocolVersion,
            SupportsBuild: supportsBuild,
            SupportsOpenDocument: supportsOpenDocument,
            Capabilities: capabilities,
            BlockingReasons: blockingReasons,
            CheckedAtUtc: checkedAt);
    }

    private static bool IsSupportedRevitVersion(string version)
    {
        var year = NormalizeRevitYear(version);
        return year is not null && SupportedRevitYears.Contains(year);
    }

    private static string? NormalizeRevitYear(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var trimmed = raw.Trim();
        var dotIndex = trimmed.IndexOf('.');
        var head = dotIndex > 0 ? trimmed[..dotIndex] : trimmed;
        return SupportedRevitYears.Contains(head) ? head : trimmed;
    }

    private static bool IsCompatibleProtocol(string? protocolVersion)
    {
        if (string.IsNullOrWhiteSpace(protocolVersion)) return true;
        var trimmed = protocolVersion.Trim();
        var dotIndex = trimmed.IndexOf('.');
        var major = dotIndex > 0 ? trimmed[..dotIndex] : trimmed;
        return string.Equals(major, "1", StringComparison.Ordinal);
    }
}
