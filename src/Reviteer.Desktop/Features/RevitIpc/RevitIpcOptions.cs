namespace Reviteer.Desktop.Features.RevitIpc;

/// <summary>
/// Configuration options for the asynchronous Revit Named Pipe IPC client.
/// </summary>
public sealed class RevitIpcOptions
{
    /// <summary>
    /// Default Named Pipe name matching RevitBridge's NamedPipeServerOptions.DefaultPipeName.
    /// </summary>
    public const string DefaultPipeName = "reviteer-revit-bridge";

    /// <summary>
    /// Default maximum frame payload size (16 MiB).
    /// </summary>
    public const int DefaultMaxPayloadBytes = 16 * 1024 * 1024;

    /// <summary>
    /// Named Pipe name (without the \\.\pipe\ prefix).
    /// </summary>
    public string PipeName { get; set; } = DefaultPipeName;

    /// <summary>
    /// Timeout when connecting to the RevitBridge Named Pipe server.
    /// </summary>
    public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Per-request round-trip timeout for sending a frame and receiving its response.
    /// </summary>
    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Round-trip timeout for <c>buildModel</c>, which runs on its own connection. The bridge's build
    /// timeouts are longer so the bridge never gives up before the desktop does.
    /// </summary>
    public TimeSpan BuildRequestTimeout { get; set; } = TimeSpan.FromMinutes(30);

    /// <summary>
    /// Maximum allowed UTF-8 JSON payload size in bytes for outgoing and incoming frames.
    /// </summary>
    public int MaxPayloadBytes { get; set; } = DefaultMaxPayloadBytes;

    internal void Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(PipeName);

        if (ConnectTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(ConnectTimeout),
                ConnectTimeout,
                "ConnectTimeout must be positive.");
        }

        if (RequestTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(RequestTimeout),
                RequestTimeout,
                "RequestTimeout must be positive.");
        }

        if (BuildRequestTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(BuildRequestTimeout),
                BuildRequestTimeout,
                "BuildRequestTimeout must be positive.");
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxPayloadBytes);
    }
}
