namespace Reviteer.RevitBridge.Features.ExecutionHost;

/// <summary>
/// Configuration options controlling Revit UI-thread command queuing,
/// deterministic failure preprocessing, and unattended dialog suppression.
/// </summary>
public sealed class ExecutionHostOptions
{
    /// <summary>
    /// Default timeout applied while waiting for a queued command to execute on Revit's UI thread.
    /// </summary>
    public static readonly TimeSpan DefaultCommandTimeout = TimeSpan.FromMinutes(2);

    /// <summary>
    /// Default idle timeout for <c>buildModel</c>: the build may run indefinitely while it keeps reporting
    /// progress, and only times out after this long without any. Must stay at or above the desktop wait.
    /// </summary>
    public static readonly TimeSpan DefaultBuildIdleTimeout = TimeSpan.FromMinutes(30);

    /// <summary>
    /// Default maximum number of pending commands buffered in the execution queue.
    /// </summary>
    public const int DefaultMaxQueuedCommands = 256;

    /// <summary>
    /// Default maximum number of commands drained per ExternalEvent callback.
    /// </summary>
    public const int DefaultMaxCommandsPerRaise = 16;

    /// <summary>
    /// Default maximum number of failure resolution passes allowed per transaction before rolling back.
    /// </summary>
    public const int DefaultMaxResolutionPasses = 5;

    /// <summary>
    /// Default Win32 / Revit TaskDialog override result (1 = OK).
    /// </summary>
    public const int DefaultDialogOverrideResult = 1;

    /// <summary>
    /// Maximum duration a caller waits for a queued command to complete.
    /// </summary>
    public TimeSpan CommandTimeout { get; set; } = DefaultCommandTimeout;

    /// <summary>
    /// Maximum time <c>buildModel</c> may go without reporting progress before the caller stops waiting.
    /// </summary>
    public TimeSpan BuildIdleTimeout { get; set; } = DefaultBuildIdleTimeout;

    /// <summary>
    /// Maximum number of non-completed commands allowed in the queue concurrently.
    /// </summary>
    public int MaxQueuedCommands { get; set; } = DefaultMaxQueuedCommands;

    /// <summary>
    /// Maximum number of commands executed during a single ExternalEvent UI callback before re-raising.
    /// </summary>
    public int MaxCommandsPerRaise { get; set; } = DefaultMaxCommandsPerRaise;

    /// <summary>
    /// Whether Revit warnings are deleted deterministically during failure preprocessing.
    /// </summary>
    public bool SuppressWarnings { get; set; } = true;

    /// <summary>
    /// Whether resolvable Revit errors are automatically resolved up to <see cref="MaxResolutionPasses"/>.
    /// </summary>
    public bool AutoResolveErrors { get; set; } = true;

    /// <summary>
    /// Maximum failure resolution passes permitted within one transaction commit before forcing rollback.
    /// </summary>
    public int MaxResolutionPasses { get; set; } = DefaultMaxResolutionPasses;

    /// <summary>
    /// Whether modal dialogs and TaskDialogs are suppressed during unattended execution.
    /// </summary>
    public bool SuppressDialogs { get; set; } = true;

    /// <summary>
    /// Result code passed to <c>DialogBoxShowingEventArgs.OverrideResult</c> when suppressing dialogs.
    /// </summary>
    public int DefaultDialogResult { get; set; } = DefaultDialogOverrideResult;

    internal void Validate()
    {
        if (CommandTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(CommandTimeout),
                CommandTimeout,
                "CommandTimeout must be positive.");
        }

        if (BuildIdleTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(BuildIdleTimeout), BuildIdleTimeout, "BuildIdleTimeout must be positive.");
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxQueuedCommands);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxCommandsPerRaise);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxResolutionPasses);
    }
}
