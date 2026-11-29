namespace Reviteer.RevitBridge.Features.ExecutionHost;

/// <summary>
/// Severity levels mirroring Revit's <c>FailureSeverity</c> enumeration.
/// </summary>
public enum RevitFailureSeverity
{
    None = 0,
    Warning = 1,
    Error = 2,
    DocumentCorruption = 3
}

/// <summary>
/// Processing outcomes mirroring Revit's <c>FailureProcessingResult</c> enumeration.
/// </summary>
public enum RevitFailureOutcome
{
    Continue = 0,
    ProceedWithCommit = 1,
    ProceedWithRollBack = 2
}

/// <summary>
/// Deterministic disposition recorded for each preprocessed Revit failure message.
/// </summary>
public enum FailureDisposition
{
    Ignored = 0,
    DeletedWarning = 1,
    ResolvedError = 2,
    RolledBack = 3
}

/// <summary>
/// Resolution types mirroring Revit's <c>FailureResolutionType</c> enumeration.
/// </summary>
public enum RevitFailureResolutionType
{
    Default = 0,
    DetachElements = 1,
    UnlockConstraints = 2,
    FixElements = 3,
    MoveElements = 4,
    SetValue = 5,
    SkipElements = 6,
    CreateElements = 7,
    QuitEditMode = 8,
    DeleteElements = 9,
    Others = 10
}

/// <summary>
/// Revit-agnostic descriptor of a single <c>FailureMessageAccessor</c>.
/// </summary>
public sealed record FailureMessageDescriptor(
    Guid DefinitionId,
    RevitFailureSeverity Severity,
    string Description,
    IReadOnlyList<long> FailingElementIds,
    bool HasResolutions,
    string? DefaultResolutionCaption = null,
    IReadOnlyList<RevitFailureResolutionType>? PermittedResolutionTypes = null);

/// <summary>
/// Structured diagnostic record emitted for every warning/error seen during transaction preprocessing.
/// </summary>
public sealed record FailureEventRecord(
    DateTimeOffset TimestampUtc,
    Guid DefinitionId,
    RevitFailureSeverity Severity,
    string Description,
    IReadOnlyList<long> FailingElementIds,
    FailureDisposition Disposition,
    string? ResolutionCaption = null);

/// <summary>
/// Adapter abstraction over Revit's <c>FailuresAccessor</c> for deterministic testing and isolation.
/// </summary>
public interface IFailureOperations
{
    /// <summary>
    /// Returns all failure messages posted to the current transaction.
    /// </summary>
    IReadOnlyList<FailureMessageDescriptor> GetFailureMessages();

    /// <summary>
    /// Deletes the specified warning message from the transaction.
    /// </summary>
    void DeleteWarning(FailureMessageDescriptor failure);

    /// <summary>
    /// Applies the default resolution to the specified error message.
    /// </summary>
    void ResolveFailure(FailureMessageDescriptor failure);

    /// <summary>
    /// Applies a specific resolution type (or default if <see langword="null"/>) to the specified error message,
    /// returning <see langword="false"/> if Revit rejects the resolution attempt.
    /// </summary>
    bool TryResolveFailure(FailureMessageDescriptor failure, RevitFailureResolutionType? resolutionType = null)
    {
        ResolveFailure(failure);
        return true;
    }

    /// <summary>
    /// Deletes the specified failing elements from the transaction as a last-resort non-fatal recovery.
    /// </summary>
    bool DeleteElements(IReadOnlyList<long> elementIds) => false;
}

/// <summary>
/// Thread-safe sink recording deterministic failure dispositions for QA reporting.
/// </summary>
public interface IFailureCaptureSink
{
    /// <summary>
    /// Records a processed failure event.
    /// </summary>
    void Record(FailureEventRecord record);

    /// <summary>
    /// Returns a snapshot of recorded failure events in insertion order.
    /// </summary>
    IReadOnlyList<FailureEventRecord> GetRecords();

    /// <summary>
    /// Clears all recorded failure events.
    /// </summary>
    void Clear();
}

/// <summary>
/// Structured diagnostic record emitted when an unattended Revit dialog is suppressed.
/// </summary>
public sealed record SuppressedDialogRecord(
    DateTimeOffset TimestampUtc,
    string DialogId,
    string? Message,
    bool IsTaskDialog,
    int OverrideResult);

/// <summary>
/// Thread-safe sink recording suppressed modal/task dialogs during unattended execution.
/// </summary>
public interface IDialogCaptureSink
{
    /// <summary>
    /// Records a suppressed dialog event.
    /// </summary>
    void Record(SuppressedDialogRecord record);

    /// <summary>
    /// Returns a snapshot of recorded suppressed dialogs in insertion order.
    /// </summary>
    IReadOnlyList<SuppressedDialogRecord> GetRecords();

    /// <summary>
    /// Clears all recorded suppressed dialogs.
    /// </summary>
    void Clear();
}
