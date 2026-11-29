using Microsoft.Extensions.Logging;

namespace Reviteer.RevitBridge.Features.ExecutionHost;

/// <summary>
/// Deterministic failure preprocessing strategy backing Revit's <c>IFailuresPreprocessor</c>.
/// Suppresses warnings, attempts bounded auto-resolution on resolvable errors, and forces
/// a clean rollback on unresolvable errors or document corruption.
/// </summary>
public sealed partial class RevitFailureProcessor
{
    private readonly ExecutionHostOptions _options;
    private readonly IFailureCaptureSink _captureSink;
    private readonly ILogger<RevitFailureProcessor> _logger;
    private int _resolutionPassCount;

    public RevitFailureProcessor(
        ExecutionHostOptions options,
        IFailureCaptureSink captureSink,
        ILogger<RevitFailureProcessor> logger)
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
    /// Gets the number of error-resolution commit passes already attempted by this processor instance.
    /// </summary>
    public int ResolutionPassCount => _resolutionPassCount;

    /// <summary>
    /// Resets the resolution pass counter for reuse across independent transactions.
    /// </summary>
    public void ResetPassCount() => _resolutionPassCount = 0;

    /// <summary>
    /// Evaluates all posted failures deterministically and instructs Revit how to proceed.
    /// </summary>
    public RevitFailureOutcome ProcessFailures(IFailureOperations accessor)
    {
        ArgumentNullException.ThrowIfNull(accessor);

        var messages = accessor.GetFailureMessages();
        if (messages.Count == 0)
        {
            return RevitFailureOutcome.Continue;
        }

        // Sort deterministically so identical runs record failures in identical order.
        var ordered = messages
            .OrderByDescending(m => m.Severity)
            .ThenBy(m => m.DefinitionId)
            .ThenBy(m => m.Description, StringComparer.Ordinal)
            .ToArray();

        var mustRollBack = false;
        var resolvedAnyError = false;

        foreach (var message in ordered)
        {
            switch (message.Severity)
            {
                case RevitFailureSeverity.DocumentCorruption:
                    Record(message, FailureDisposition.RolledBack);
                    LogFatalFailure(_logger, message.Severity, message.DefinitionId, message.Description);
                    mustRollBack = true;
                    break;

                case RevitFailureSeverity.Warning:
                    if (_options.SuppressWarnings)
                    {
                        accessor.DeleteWarning(message);
                        Record(message, FailureDisposition.DeletedWarning);
                        LogWarningSuppressed(_logger, message.DefinitionId, message.Description);
                    }
                    else
                    {
                        Record(message, FailureDisposition.Ignored);
                    }

                    break;

                case RevitFailureSeverity.Error:
                    if (_options.AutoResolveErrors
                        && message.HasResolutions
                        && _resolutionPassCount < _options.MaxResolutionPasses)
                    {
                        accessor.ResolveFailure(message);
                        Record(message, FailureDisposition.ResolvedError);
                        LogErrorResolved(_logger, message.DefinitionId, message.Description, message.DefaultResolutionCaption ?? "default");
                        resolvedAnyError = true;
                    }
                    else
                    {
                        Record(message, FailureDisposition.RolledBack);
                        LogFatalFailure(_logger, message.Severity, message.DefinitionId, message.Description);
                        mustRollBack = true;
                    }

                    break;

                case RevitFailureSeverity.None:
                default:
                    Record(message, FailureDisposition.Ignored);
                    break;
            }
        }

        if (mustRollBack)
        {
            return RevitFailureOutcome.ProceedWithRollBack;
        }

        if (resolvedAnyError)
        {
            _resolutionPassCount++;
            return RevitFailureOutcome.ProceedWithCommit;
        }

        return RevitFailureOutcome.Continue;
    }

    private void Record(FailureMessageDescriptor message, FailureDisposition disposition)
    {
        _captureSink.Record(new FailureEventRecord(
            TimestampUtc: DateTimeOffset.UtcNow,
            DefinitionId: message.DefinitionId,
            Severity: message.Severity,
            Description: message.Description,
            FailingElementIds: message.FailingElementIds,
            Disposition: disposition,
            ResolutionCaption: disposition == FailureDisposition.ResolvedError
                ? message.DefaultResolutionCaption
                : null));
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Suppressed Revit warning {DefinitionId}: {Description}")]
    private static partial void LogWarningSuppressed(ILogger logger, Guid definitionId, string description);

    [LoggerMessage(Level = LogLevel.Information, Message = "Resolved Revit error {DefinitionId} using '{Resolution}': {Description}")]
    private static partial void LogErrorResolved(ILogger logger, Guid definitionId, string resolution, string description);

    [LoggerMessage(Level = LogLevel.Error, Message = "Rolling back transaction due to {Severity} {DefinitionId}: {Description}")]
    private static partial void LogFatalFailure(ILogger logger, RevitFailureSeverity severity, Guid definitionId, string description);
}
