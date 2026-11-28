namespace Reviteer.RevitBridge.Features.NamedPipeServer;

/// <summary>
/// Configuration options for the ACL-restricted RevitBridge Named Pipe server.
/// </summary>
public sealed class NamedPipeServerOptions
{
    /// <summary>
    /// Default Named Pipe name used by Reviteer Desktop and RevitBridge.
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
    /// Maximum number of concurrent pipe server instances (1..254).
    /// </summary>
    public int MaxConcurrentInstances { get; set; } = 4;

    /// <summary>
    /// Maximum allowed UTF-8 JSON payload size in bytes for incoming and outgoing frames.
    /// </summary>
    public int MaxPayloadBytes { get; set; } = DefaultMaxPayloadBytes;

    /// <summary>
    /// Per-request execution timeout applied to command handlers.
    /// </summary>
    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Grace period when draining active connections during server shutdown.
    /// </summary>
    public TimeSpan ShutdownTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Returns a process-scoped pipe name for hosting a dedicated Revit instance.
    /// </summary>
    public static string GetPipeNameForProcess(int processId)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(processId);
        return $"{DefaultPipeName}-{processId}";
    }

    internal void Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(PipeName);

        if (MaxConcurrentInstances is < 1 or > 254)
        {
            throw new ArgumentOutOfRangeException(
                nameof(MaxConcurrentInstances),
                MaxConcurrentInstances,
                "MaxConcurrentInstances must be between 1 and 254.");
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxPayloadBytes);

        if (RequestTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(RequestTimeout),
                RequestTimeout,
                "RequestTimeout must be positive.");
        }

        if (ShutdownTimeout < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(ShutdownTimeout),
                ShutdownTimeout,
                "ShutdownTimeout cannot be negative.");
        }
    }
}
