import type {
  ConversionQuestion,
  ConversionQuestionOption,
  GuidedIntentSnapshot,
  GuidedQuestionAnswerResponse,
  GuidedQuestionRecord,
} from '@/shared/contracts/generated';

export function makeQuestion(
  order: number,
  dependencyIds: string[] = [],
  verifiedLabel = 'Verify',
): ConversionQuestion {
  const options: ConversionQuestionOption[] = [
    {
      id: 'verify',
      label: verifiedLabel,
      action: 'Verify',
      verificationTask: 'Confirm the CAD evidence before applying this mapping.',
      effect: 'KeepExistingMapping',
    },
    { id: 'defer', label: 'Defer', action: 'Defer', effect: 'Unverified' },
  ];
  return {
    version: 1,
    id: `q-${order}`,
    order,
    dependencyIds,
    prompt: `Question ${order}?`,
    options,
    recommendedOptionId: 'verify',
    rationale: 'Matches the inspected evidence.',
    evidenceIds: ['A-WALL'],
    uncertainty: null,
    decisionId: `decision-q-${order}`,
    cardRevision: 1,
  };
}

export function makeRecord(
  question: ConversionQuestion,
  status: GuidedQuestionRecord['status'] = 'Open',
  chosenOptionId?: string | null,
): GuidedQuestionRecord {
  return {
    question,
    decisionId: question.decisionId ?? `decision-${question.id}`,
    cardRevision: question.cardRevision,
    status,
    chosenOptionId,
    isAssumption: false,
  };
}

export function makeSnapshot(
  intentId: string,
  overrides: Partial<GuidedIntentSnapshot> = {},
): GuidedIntentSnapshot {
  return {
    version: 3,
    intentId,
    sequence: 1,
    previewRevision: 4,
    state: 'AwaitingAnswer',
    reason: 'QuestionsAvailable',
    nextAction: 'AnswerQuestion',
    deliveryMode: 'AppManagedBatch',
    questions: [],
    unresolvedDecisions: [],
    current: true,
    hasNewerState: false,
    errorCode: 'None',
    retryable: false,
    buildPlan: null,
    budget: null,
    ...overrides,
  };
}

export function makeAnswerResponse(
  snapshot: GuidedIntentSnapshot,
  overrides: Partial<GuidedQuestionAnswerResponse> = {},
): GuidedQuestionAnswerResponse {
  return {
    accepted: true,
    duplicate: false,
    operationId: 'op-42',
    snapshot,
    rejectionReason: 'None',
    ...overrides,
  };
}
