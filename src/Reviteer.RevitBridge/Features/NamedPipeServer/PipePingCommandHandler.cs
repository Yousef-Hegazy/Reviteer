using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Reviteer.Contracts;
using Reviteer.RevitBridge.Features.ExecutionHost;
using Reviteer.RevitBridge.Features.ModelBuilder;

namespace Reviteer.RevitBridge.Features.NamedPipeServer;

/// <summary>
/// Built-in Named Pipe health check handler responding to "ping" requests.
/// </summary>
public sealed class PipePingCommandHandler : IRevitPipeCommandHandler
{
    public const string CurrentProtocolVersion = "1.0";

    private readonly IRevitModelBuildAdapter? _adapter;
    private readonly RevitRuntimeMetadata? _metadata;

    public PipePingCommandHandler()
        : this(null, null)
    {
    }

    [ActivatorUtilitiesConstructor]
    public PipePingCommandHandler(
        IRevitModelBuildAdapter? adapter,
        RevitRuntimeMetadata? metadata = null)
    {
        _adapter = adapter;
        _metadata = metadata;
    }

    /// <inheritdoc />
    public string Method => "ping";

    /// <inheritdoc />
    public Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        if (!string.IsNullOrWhiteSpace(request.PayloadJson))
        {
            _ = JsonSerializer.Deserialize(request.PayloadJson, ReviteerJsonContext.Default.PingPayload)
                ?? throw new JsonException("Ping payload cannot be null.");
        }

        var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "0.1.0";
        var supportsBuild = _adapter?.IsAvailable ?? true;
        var capabilities = supportsBuild
            ? new[] { "ping", "heartbeat", "buildModel", "openDocument" }
            : new[] { "ping", "heartbeat", "openDocument" };
        var revitVersion = _metadata?.RevitVersion ?? DetectLoadedRevitVersion();
        var pong = new PongResponse(
            Status: "ok",
            ServerTimestampUtc: DateTimeOffset.UtcNow.ToString("O"),
            Version: version,
            ProtocolVersion: CurrentProtocolVersion,
            RevitVersion: revitVersion,
            Capabilities: capabilities);

        var payloadJson = JsonSerializer.Serialize(pong, ReviteerJsonContext.Default.PongResponse);
        var response = new IpcResponseEnvelope(request.Id, Ok: true, PayloadJson: payloadJson);
        return Task.FromResult(response);
    }

    private static string? DetectLoadedRevitVersion()
    {
        var loaded = AppDomain.CurrentDomain
            .GetAssemblies()
            .FirstOrDefault(a => string.Equals(a.GetName().Name, "RevitAPI", StringComparison.OrdinalIgnoreCase));
        var major = loaded?.GetName().Version?.Major;
        return major is >= 25 and <= 29 ? $"20{major}" : null;
    }
}
