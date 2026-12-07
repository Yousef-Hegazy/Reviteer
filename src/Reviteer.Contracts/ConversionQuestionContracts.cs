using System.Text.Json.Serialization;

namespace Reviteer.Contracts;

[JsonConverter(typeof(JsonStringEnumConverter<GuidedQuestionAction>))]
public enum GuidedQuestionAction { Resolve, Verify, Wait, ProposePartialExport, Defer }
[JsonConverter(typeof(JsonStringEnumConverter<GuidedDecisionStatus>))]
public enum GuidedDecisionStatus { Open, VerificationPending, LocalReviewRequired, Resolved, Deferred, Blocked }
[JsonConverter(typeof(JsonStringEnumConverter<GuidedIntentState>))]
public enum GuidedIntentState { Preparing, AwaitingAnswer, Checking, SimplifiedRecovery, ReadyForApproval, AdvancedRequired, Building, Completed, Retryable, Failed, Cancelled }
[JsonConverter(typeof(JsonStringEnumConverter<GuidedIntentReason>))]
public enum GuidedIntentReason { None, QuestionsAvailable, VerificationRequired, DecisionDeferred, EvidenceRequired, ReviewReady, QuestionLimitReached, ProviderFailure, BudgetExhausted, InvalidProviderResponse, ToolFailure, ToolBlocked, ToolLoopDetected, IncompleteResponse, PreviewChanged, BuildAccepted, BuildFailed, Cancelled, NoBuildableOutput, BuildPlanUnavailable, MappingReviewRequired, PartialExportApprovalRequired, AnswerQuestionUnknown, AnswerOptionUnknown, AnswerCardOutdated, AnswerNotReady, AnswerAlreadyDecided, AnswerNoteTooLong }
[JsonConverter(typeof(JsonStringEnumConverter<GuidedNextAction>))]
public enum GuidedNextAction { None, AnswerQuestion, ContinueCheck, ResolveLocalBlocker, ReviewPartialExport, ReviewInAdvanced, ApproveBuild, MonitorBuild, Retry }
[JsonConverter(typeof(JsonStringEnumConverter<GuidedDeliveryMode>))]
public enum GuidedDeliveryMode { NativeEvents, AppManagedBatch }
[JsonConverter(typeof(JsonStringEnumConverter<GuidedBudgetStatus>))]
public enum GuidedBudgetStatus { Admitted, Refused }
[JsonConverter(typeof(JsonStringEnumConverter<GuidedQuestionOptionEffect>))]
public enum GuidedQuestionOptionEffect { Unverified, KeepExistingMapping, ChangeMapping, Exclude }
[JsonConverter(typeof(JsonStringEnumConverter<GuidedMappingSource>))]
public enum GuidedMappingSource { Unknown, ExistingProfileRules, ReviewedLocalOverrides, ExistingProfileRulesAndReviewedOverrides }
[JsonConverter(typeof(JsonStringEnumConverter<GuidedBuildScopeState>))]
public enum GuidedBuildScopeState { FullBuildRequired, PartialExportProposed, PartialExportApproved }
[JsonConverter(typeof(JsonStringEnumConverter<GuidedRecoveryBlockerKind>))]
public enum GuidedRecoveryBlockerKind { NoBuildableGeometry, MissingMapping, MissingEvidence, VerificationPending, MappingReview, ExcludedContent, BuildPlanUnavailable, PreviewChanged }
[JsonConverter(typeof(JsonStringEnumConverter<GuidedRecoveryAction>))]
public enum GuidedRecoveryAction { ConfirmMapping, ProvideVerifiedInformation, RecheckDrawing }

public sealed record ConversionQuestionOption(
    string Id,
    string Label,
    GuidedQuestionAction Action = GuidedQuestionAction.Resolve,
    string? VerificationTask = null,
    GuidedQuestionOptionEffect Effect = GuidedQuestionOptionEffect.Unverified,
    string? TargetCategory = null,
    string? TargetFamily = null,
    string? TargetDisposition = null);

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
    string? ChosenOptionId = null,
    string? ApplyFailure = null,
    bool IsAssumption = false,
    string? AnswerText = null);

public sealed record GuidedUnresolvedDecision(
    string DecisionId,
    string QuestionId,
    GuidedDecisionStatus Status,
    GuidedIntentReason Reason);

public sealed record GuidedBudgetSnapshot(
    GuidedBudgetStatus Status,
    int? EstimatedMicroUsd,
    int? RemainingJobs,
    string? RefusalCode = null);

public sealed record GuidedBuildPlanSummary(
    long PreviewRevision,
    int BuildableGeometryCount,
    int ExcludedElementCount,
    int DefaultedItemCount,
    int UnresolvedItemCount,
    IReadOnlyList<string> MissingCategories,
    bool? PartialExportAvailable,
    bool? OutputExists,
    bool Validated,
    IReadOnlyList<string> BuiltCategories,
    GuidedMappingSource MappingSource,
    int VerifiedProfileMappingCount,
    int VerifiedOverrideMappingCount);

public sealed record GuidedRecoveryBlocker(
    GuidedRecoveryBlockerKind Kind,
    string? CadLayerName,
    IReadOnlyList<string> SourceElementIds,
    string? SuggestedCategory,
    string? VerificationTask,
    GuidedRecoveryAction NextAction);

public sealed record GuidedPartialExportProposal(
    long PreviewRevision,
    int BuildableGeometryCount,
    IReadOnlyList<string> BuiltCategories,
    int ExcludedElementCount,
    IReadOnlyList<string> ExcludedCadLayerNames,
    bool HasPartialContent,
    bool RequiresExplicitApproval,
    bool Approved);

public sealed record GuidedSimplifiedRecovery(
    bool QuestionLimitReached,
    bool FullBuildRequired,
    GuidedBuildScopeState BuildScope,
    GuidedRecoveryBlocker? FirstBlocker,
    GuidedPartialExportProposal? PartialExportProposal);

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
    bool HasNewerState = false,
    AiProviderErrorCode ErrorCode = AiProviderErrorCode.None,
    bool Retryable = false,
    GuidedBuildPlanSummary? BuildPlan = null,
    GuidedBudgetSnapshot? Budget = null,
    GuidedSimplifiedRecovery? SimplifiedRecovery = null,
    string? ErrorDetail = null,
    GuidedMappingPlan? MappingPlan = null,
    string? PlanSummary = null);

/// <summary>AI-proposed mappings bound to the intent's preview revision; the host applies them only after user approval.</summary>
public sealed record GuidedMappingPlan(
    string FileScopeId,
    long Revision,
    string Fingerprint,
    IReadOnlyList<McpValidatedMappingProposal> Proposals,
    int RejectedCount);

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

public sealed record GuidedQuestionProviderSelection(
    AiProviderKind ProviderKind,
    string? ProfileId,
    string ModelId);

public sealed record GuidedQuestionCommand(
    string Operation,
    string IntentId,
    string? Locale = null,
    string? QuestionId = null,
    string? OptionId = null,
    long? CardRevision = null,
    string? OperationId = null,
    long? SinceSequence = null,
    GuidedQuestionProviderSelection? Provider = null,
    bool SharingApproved = false,
    string? Note = null,
    string? AnswerText = null);
