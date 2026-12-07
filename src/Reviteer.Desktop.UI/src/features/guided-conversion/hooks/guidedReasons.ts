import type { GuidedIntentReason, GuidedIntentSnapshot } from '@/shared/contracts/generated';

export function recoveryKey(reason: GuidedIntentReason | undefined) {
  switch (reason) {
    case 'ProviderFailure': return 'guided.providerFailure';
    case 'InvalidProviderResponse': return 'guided.invalidProviderResponse';
    case 'ToolFailure':
    case 'ToolBlocked':
    case 'ToolLoopDetected':
    case 'IncompleteResponse': return 'guided.reviewIncomplete';
    case 'NoBuildableOutput': return 'guided.noBuildableOutput';
    case 'BuildPlanUnavailable': return 'guided.buildPlanUnavailable';
    case 'MappingReviewRequired': return 'guided.mappingReviewRequired';
    case 'EvidenceRequired': return 'guided.answerNeedsReview';
    case 'PreviewChanged': return 'guided.stale';
    case 'AnswerQuestionUnknown': return 'guided.answerRejected.questionUnknown';
    case 'AnswerOptionUnknown': return 'guided.answerRejected.optionUnknown';
    case 'AnswerCardOutdated': return 'guided.answerRejected.cardOutdated';
    case 'AnswerNotReady': return 'guided.answerRejected.notReady';
    case 'AnswerAlreadyDecided': return 'guided.answerRejected.alreadyDecided';
    case 'AnswerNoteTooLong': return 'guided.answerRejected.noteTooLong';
    default: return 'guided.reviewStuck';
  }
}

export function budgetRefusalKey(code?: string | null) {
  switch (code) {
    case 'monthly_allowance_exhausted': return 'guided.budgetExhausted';
    case 'entitlement_required': return 'guided.budgetEntitlement';
    case 'session_required': return 'guided.budgetSession';
    case 'managed_ai_unavailable':
    case 'gateway_unconfigured': return 'guided.budgetUnavailable';
    case 'provider_disabled':
    case 'provider_key_missing':
    case 'rate_policy_unavailable': return 'guided.budgetGatewayNotReady';
    case 'invalid_chat_request':
    case 'invalid_budget_request': return 'guided.budgetRequestRejected';
    default: return 'guided.budgetError';
  }
}

export function currentReasonKey(snapshot: GuidedIntentSnapshot | undefined) {
  if (!snapshot) return 'guided.failed';
  if (snapshot.budget?.status === 'Refused') return budgetRefusalKey(snapshot.budget.refusalCode);
  if (snapshot.errorCode === 'QuotaExhausted') {
    // Monthly exhaustion is refused at admission (handled above). A QuotaExhausted after admission means this
    // one review hit its per-review spend ceiling, so never tell the user their monthly allowance is gone.
    return snapshot.budget?.remainingJobs === 0 ? 'guided.budgetExhausted' : 'guided.budgetReviewLimit';
  }
  if (snapshot.errorCode === 'AttemptLimitReached') return 'guided.attemptLimitReached';
  if (snapshot.errorCode === 'ManagedProxyUnconfigured') return 'guided.budgetGatewayNotReady';
  if (snapshot.errorCode === 'ManagedAuthRequired') return 'guided.budgetSession';
  if (snapshot.errorCode === 'RateLimited') return 'guided.rateLimited';
  if (snapshot.errorCode === 'NetworkError' || snapshot.errorCode === 'Timeout') return 'guided.budgetUnavailable';
  return recoveryKey(snapshot.reason);
}
