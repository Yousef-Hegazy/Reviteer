using System.Text.Json.Serialization;

namespace Reviteer.Contracts;

/// <summary>
/// Envelope for incoming Photino IPC requests from the frontend.
/// </summary>
public sealed record IpcRequestEnvelope(
    string Id,
    string Method,
    string? PayloadJson = null);

/// <summary>
/// Envelope for outgoing Photino IPC responses to the frontend.
/// </summary>
public sealed record IpcResponseEnvelope(
    string Id,
    bool Ok,
    string? PayloadJson = null,
    string? Error = null);

/// <summary>
/// Request payload for the health ping IPC method.
/// </summary>
public sealed record PingPayload(string? ClientTimestamp = null);

/// <summary>
/// Response payload for the health ping IPC method.
/// </summary>
public sealed record PongResponse(
    string Status,
    string ServerTimestampUtc,
    string Version);

/// <summary>
/// Compile-time System.Text.Json source generation context for Reviteer contracts.
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(RawCadGraph))]
[JsonSerializable(typeof(SemanticBuildingModel))]
[JsonSerializable(typeof(FirmProfile))]
[JsonSerializable(typeof(IpcRequestEnvelope))]
[JsonSerializable(typeof(IpcResponseEnvelope))]
[JsonSerializable(typeof(PingPayload))]
[JsonSerializable(typeof(PongResponse))]
public partial class ReviteerJsonContext : JsonSerializerContext
{
}
