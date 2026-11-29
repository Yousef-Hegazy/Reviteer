using Microsoft.Extensions.Logging;

namespace Reviteer.RevitBridge.Features.ExecutionHost;

/// <summary>
/// Deterministic failure preprocessing strategy backing Revit's <c>IFailuresPreprocessor</c>.
/// Suppresses warnings, escalates through untried permitted resolutions on resolvable errors
/// (including dropping individual failing elements via <c>DeleteElements</c> rather than rolling back),
/// and caps commit cycles per transaction to prevent resolution loops.
/// </summary>
public sealed partial class RevitFailureProcessor
{
    private static readonly RevitFailureResolutionType[] ResolutionPreferenceOrder =
    [
        RevitFailureResolutionType.DetachElements,
        RevitFailureResolutionType.UnlockConstraints,
        RevitFailureResolutionType.FixElements,
        RevitFailureResolutionType.MoveElements,
        RevitFailureResolutionType.SetValue,
        RevitFailureResolutionType.SkipElements,
        RevitFailureResolutionType.Default,
        RevitFailureResolutionType.CreateElements,
        RevitFailureResolutionType.QuitEditMode,
        RevitFailureResolutionType.Others,
        RevitFailureResolutionType.DeleteElements
    ];

    private readonly ExecutionHostOptions _options;
    private readonly IFailureCaptureSink _captureSink;
    private readonly ILogger<RevitFailureProcessor> _logger;
    private readonly Dictionary<FailureAttemptKey, HashSet<RevitFailureResolutionType>> _attemptedResolutions = [];
    private readonly HashSet<FailureAttemptKey> _deleteElementsAttempted = [];
    private int _resolutionPassCount;
    private bool _loggedMaxCapRollback;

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
    /// Resets per-transaction resolution counters and attempted-resolution tracking.
    /// </summary>
    public void ResetPassCount()
    {
        _resolutionPassCount = 0;
        _attemptedResolutions.Clear();
        _deleteElementsAttempted.Clear();
        _loggedMaxCapRollback = false;
    }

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
                    if (TryHandleError(accessor, message))
                    {
                        resolvedAnyError = true;
                    }
                    else
                    {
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

    private bool TryHandleError(IFailureOperations accessor, FailureMessageDescriptor message)
    {
        if (!_options.AutoResolveErrors)
        {
            Record(message, FailureDisposition.RolledBack);
            LogFatalFailure(_logger, message.Severity, message.DefinitionId, message.Description);
            return false;
        }

        if (_resolutionPassCount >= _options.MaxResolutionPasses)
        {
            Record(message, FailureDisposition.RolledBack);
            if (!_loggedMaxCapRollback)
            {
                LogFatalFailure(_logger, message.Severity, message.DefinitionId, message.Description);
                _loggedMaxCapRollback = true;
            }

            return false;
        }

        var key = FailureAttemptKey.Create(message.DefinitionId, message.FailingElementIds);
        if (!_attemptedResolutions.TryGetValue(key, out var attemptedTypes))
        {
            attemptedTypes = [];
            _attemptedResolutions[key] = attemptedTypes;
        }

        foreach (var candidateType in GetOrderedCandidateResolutions(message))
        {
            if (!attemptedTypes.Add(candidateType))
            {
                continue;
            }

            if (accessor.TryResolveFailure(message, candidateType))
            {
                var caption = candidateType == RevitFailureResolutionType.Default
                              && !string.IsNullOrWhiteSpace(message.DefaultResolutionCaption)
                    ? message.DefaultResolutionCaption
                    : candidateType.ToString();
                Record(message, FailureDisposition.ResolvedError, caption);
                LogErrorResolved(_logger, message.DefinitionId, caption, message.Description);
                return true;
            }
        }

        if (message.FailingElementIds.Count > 0
            && _deleteElementsAttempted.Add(key)
            && accessor.DeleteElements(message.FailingElementIds))
        {
            Record(message, FailureDisposition.ResolvedError, "DeleteElements");
            LogElementsDeleted(_logger, message.DefinitionId, message.FailingElementIds.Count, message.Description);
            return true;
        }

        Record(message, FailureDisposition.RolledBack);
        LogFatalFailure(_logger, message.Severity, message.DefinitionId, message.Description);
        return false;
    }

    private static IEnumerable<RevitFailureResolutionType> GetOrderedCandidateResolutions(FailureMessageDescriptor message)
    {
        if (message.PermittedResolutionTypes is { Count: > 0 } permitted)
        {
            var permittedSet = permitted.ToHashSet();
            foreach (var preferred in ResolutionPreferenceOrder)
            {
                if (permittedSet.Contains(preferred))
                {
                    yield return preferred;
                }
            }

            yield break;
        }

        if (message.HasResolutions)
        {
            yield return RevitFailureResolutionType.Default;
        }
    }

    private void Record(
        FailureMessageDescriptor message,
        FailureDisposition disposition,
        string? resolutionCaption = null)
    {
        _captureSink.Record(new FailureEventRecord(
            TimestampUtc: DateTimeOffset.UtcNow,
            DefinitionId: message.DefinitionId,
            Severity: message.Severity,
            Description: message.Description,
            FailingElementIds: message.FailingElementIds,
            Disposition: disposition,
            ResolutionCaption: disposition == FailureDisposition.ResolvedError
                ? resolutionCaption ?? message.DefaultResolutionCaption
                : null));
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Suppressed Revit warning {DefinitionId}: {Description}")]
    private static partial void LogWarningSuppressed(ILogger logger, Guid definitionId, string description);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Resolved Revit error {DefinitionId} using '{Resolution}': {Description}")]
    private static partial void LogErrorResolved(ILogger logger, Guid definitionId, string resolution, string description);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Dropped {ElementCount} failing element(s) for Revit error {DefinitionId}: {Description}")]
    private static partial void LogElementsDeleted(ILogger logger, Guid definitionId, int elementCount, string description);

    [LoggerMessage(Level = LogLevel.Error, Message = "Rolling back transaction due to {Severity} {DefinitionId}: {Description}")]
    private static partial void LogFatalFailure(ILogger logger, RevitFailureSeverity severity, Guid definitionId, string description);

    private readonly record struct FailureAttemptKey(Guid DefinitionId, string SortedElementIds)
    {
        public static FailureAttemptKey Create(Guid definitionId, IReadOnlyList<long> elementIds)
        {
            if (elementIds.Count == 0)
            {
                return new(definitionId, string.Empty);
            }

            var sorted = elementIds.Order().ToArray();
            return new(definitionId, string.Join(",", sorted));
        }
    }
}
