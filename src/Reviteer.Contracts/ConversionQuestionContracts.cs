namespace Reviteer.Contracts;

public enum GuidedQuestionAction { Resolve, Verify, Defer }
public enum GuidedDecisionStatus { Open, VerificationPending, Resolved, Deferred, Blocked }
public enum GuidedIntentState { Preparing, AwaitingAnswer, Checking, ReadyForApproval, AdvancedRequired, Building, Completed, Retryable, Failed, Cancelled }
public enum GuidedIntentReason { None, QuestionsAvailable, VerificationRequired, DecisionDeferred, EvidenceRequired, ProviderFailure, BudgetExhausted, InvalidProviderResponse, ToolFailure, ToolBlocked, ToolLoopDetected, IncompleteResponse, PreviewChanged, BuildAccepted, BuildFailed, Cancelled }
public enum GuidedNextAction { None, AnswerQuestion, ContinueCheck, ReviewInAdvanced, ApproveBuild, MonitorBuild, Retry }
public enum GuidedDeliveryMode { NativeEvents, Snapshot }

public sealed record ConversionQuestionOption(
    string Id,
    string Label,
    GuidedQuestionAction Action = GuidedQuestionAction.Resolve,
    string? VerificationTask = null);

public sealed record ConversionQuestion(
    int Version,
    string Id,
    int Order,
    IReadOnlyList<string> DependencyIds,
    string Prompt,
    IReadOnlyList<ConversionQuestionOption> Options,
    string RecommendedOptionId,
    string Rationale,
    IReadOnlyList<string> EvidenceIds,
    string? Uncertainty,
    string? DecisionId = null,
    long CardRevision = 1);

public sealed record ConversionQuestionBatch(
    int Version,
    IReadOnlyList<ConversionQuestion> Questions,
    string? BuildJobScopeId = null);

public sealed record GuidedQuestionRecord(
    ConversionQuestion Question,
    string DecisionId,
    long CardRevision,
    GuidedDecisionStatus Status,
    string? ChosenOptionId = null);

public sealed record GuidedUnresolvedDecision(
    string DecisionId,
    string QuestionId,
    GuidedDecisionStatus Status,
    GuidedIntentReason Reason);

public sealed record GuidedIntentSnapshot(
    int Version,
    string IntentId,
    long Sequence,
    long PreviewRevision,
    GuidedIntentState State,
    GuidedIntentReason Reason,
    GuidedNextAction NextAction,
    GuidedDeliveryMode DeliveryMode,
    IReadOnlyList<GuidedQuestionRecord> Questions,
    IReadOnlyList<GuidedUnresolvedDecision> UnresolvedDecisions,
    string? AcceptedBuildJobId = null,
    bool Current = true,
    bool HasNewerState = false);

public sealed record GuidedQuestionAnswerRequest(
    string IntentId,
    string QuestionId,
    long CardRevision,
    string OptionId,
    string OperationId);

public sealed record GuidedQuestionAnswerResponse(
    bool Accepted,
    bool Duplicate,
    string OperationId,
    GuidedIntentSnapshot Snapshot,
    GuidedIntentReason RejectionReason = GuidedIntentReason.None);

public sealed record GuidedQuestionSnapshotRequest(string IntentId, long SinceSequence);

public sealed record GuidedQuestionCommand(
    string Operation,
    string IntentId,
    string? Locale = null,
    string? QuestionId = null,
    string? OptionId = null,
    long? CardRevision = null,
    string? OperationId = null,
    long? SinceSequence = null,
    string? ProviderKind = null,
    string? ProfileId = null,
    string? ModelId = null,
    bool SharingApproved = false,
    string? Note = null);
