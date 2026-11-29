using Microsoft.Extensions.Logging;

namespace Reviteer.RevitBridge.Features.ExecutionHost;

/// <summary>
/// Decision returned by <see cref="RevitDialogSuppressionPolicy"/> for a modal/task dialog event.
/// </summary>
public readonly record struct DialogSuppressionDecision(bool ShouldSuppress, int OverrideResult);

/// <summary>
/// Deterministic policy controlling unattended suppression of Revit <c>DialogBoxShowing</c> popups.
/// </summary>
public sealed partial class RevitDialogSuppressionPolicy
{
    private readonly ExecutionHostOptions _options;
    private readonly IDialogCaptureSink _captureSink;
    private readonly ILogger<RevitDialogSuppressionPolicy> _logger;

    public RevitDialogSuppressionPolicy(
        ExecutionHostOptions options,
        IDialogCaptureSink captureSink,
        ILogger<RevitDialogSuppressionPolicy> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(captureSink);
        ArgumentNullException.ThrowIfNull(logger);

        options.Validate();
        _options = options;
        _captureSink = captureSink;
        _logger = logger;
    }

    /// <summary>
    /// Evaluates an incoming dialog notification and records suppressed dialogs.
    /// </summary>
    public DialogSuppressionDecision Evaluate(string dialogId, string? message, bool isTaskDialog)
    {
        if (!_options.SuppressDialogs)
        {
            return new DialogSuppressionDecision(ShouldSuppress: false, OverrideResult: 0);
        }

        var normalizedId = string.IsNullOrWhiteSpace(dialogId) ? "unknown-dialog" : dialogId;
        var overrideResult = _options.DefaultDialogResult;

        _captureSink.Record(new SuppressedDialogRecord(
            TimestampUtc: DateTimeOffset.UtcNow,
            DialogId: normalizedId,
            Message: message,
            IsTaskDialog: isTaskDialog,
            OverrideResult: overrideResult));

        LogDialogSuppressed(_logger, normalizedId, isTaskDialog, overrideResult);
        return new DialogSuppressionDecision(ShouldSuppress: true, OverrideResult: overrideResult);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Suppressed Revit dialog '{DialogId}' (taskDialog={IsTaskDialog}, overrideResult={OverrideResult}).")]
    private static partial void LogDialogSuppressed(ILogger logger, string dialogId, bool isTaskDialog, int overrideResult);
}
