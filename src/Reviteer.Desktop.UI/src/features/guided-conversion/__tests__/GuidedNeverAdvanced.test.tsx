import '@/shared/i18n/i18n';
import i18n from '@/shared/i18n/i18n';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen } from '@testing-library/react';
import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import { useGuidedSession } from '@/features/guided-conversion/api/useGuidedQuestions';
import { GuidedReview } from '@/features/guided-conversion/components/GuidedReview';
import { photinoBridge } from '@/shared/bridge/photinoBridge';
import type {
  GuidedIntentReason, GuidedIntentSnapshot, GuidedIntentState, GuidedRecoveryBlockerKind,
} from '@/shared/contracts/generated';
import { makeQuestion, makeRecord, makeSnapshot } from './guidedTestFixtures';

// GUIDE-05: Simplified never routes to Advanced. The only way there is the header mode switch.
const intentId = 'intent-never-advanced';
const ADVANCED = /advanced|hand-?off|المتقدم/i;

const reasons: GuidedIntentReason[] = [
  'None', 'QuestionsAvailable', 'VerificationRequired', 'DecisionDeferred', 'EvidenceRequired', 'ReviewReady',
  'QuestionLimitReached', 'ProviderFailure', 'BudgetExhausted', 'InvalidProviderResponse', 'ToolFailure', 'ToolBlocked',
  'ToolLoopDetected', 'IncompleteResponse', 'PreviewChanged', 'BuildAccepted', 'BuildFailed', 'Cancelled',
  'NoBuildableOutput', 'BuildPlanUnavailable', 'MappingReviewRequired', 'PartialExportApprovalRequired',
  'AnswerQuestionUnknown', 'AnswerOptionUnknown', 'AnswerCardOutdated', 'AnswerNotReady', 'AnswerAlreadyDecided',
  'AnswerNoteTooLong',
];
const states: GuidedIntentState[] = [
  'Preparing', 'AwaitingAnswer', 'Checking', 'SimplifiedRecovery', 'ReadyForApproval', 'AdvancedRequired',
  'Building', 'Completed', 'Retryable', 'Failed', 'Cancelled',
];
const blockers: GuidedRecoveryBlockerKind[] = [
  'NoBuildableGeometry', 'MissingMapping', 'MissingEvidence', 'VerificationPending', 'MappingReview',
  'ExcludedContent', 'BuildPlanUnavailable', 'PreviewChanged',
];

const plan = {
  previewRevision: 4, buildableGeometryCount: 3, excludedElementCount: 0, defaultedItemCount: 0, unresolvedItemCount: 0,
  missingCategories: [], partialExportAvailable: false, outputExists: false, validated: true, builtCategories: ['Walls'],
  mappingSource: 'ExistingProfileRules' as const, verifiedProfileMappingCount: 1, verifiedOverrideMappingCount: 0,
};

function renderReview() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <GuidedReview t={i18n.getFixedT(i18n.language)} language="en" connected ready revision={4} canPrepare
        preparing={false} hasDrawing prepare={vi.fn().mockResolvedValue({ ok: true, revision: 4 })} onReview={vi.fn()} />
    </QueryClientProvider>,
  );
}

function host(snapshot: GuidedIntentSnapshot) {
  return vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
    if (method === 'auth.status') return { signedIn: true, entitled: true, remainingJobs: 2, deviceHashPrefix: 'a1b2c3d4e5f6' };
    return snapshot;
  });
}

async function expectNoAdvanced() {
  await screen.findByRole('button', { name: i18n.t('guided.restart') });
  for (const control of screen.queryAllByRole('button')) {
    expect(control.textContent ?? '', `button "${control.textContent}"`).not.toMatch(ADVANCED);
  }
  expect(document.body.textContent ?? '').not.toMatch(ADVANCED);
}

beforeEach(async () => {
  await i18n.changeLanguage('en');
  useGuidedSession.getState().setIntent({
    id: intentId, revision: 4, provider: { providerKind: 'PersonalDeepSeek', modelId: 'deepseek-chat' },
  });
});
afterEach(() => {
  vi.restoreAllMocks();
  useGuidedSession.getState().setIntent(null);
});

it.each(states)('renders no Advanced link or option in the %s stage', async (state) => {
  const question = makeQuestion(1);
  const invoke = host(makeSnapshot(intentId, {
    state, reason: 'None', nextAction: 'None', buildPlan: plan,
    questions: state === 'AwaitingAnswer' ? [makeRecord(question)] : [],
  }));
  renderReview();
  await expectNoAdvanced();
  expect(invoke).not.toHaveBeenCalledWith('ai.guidedQuestions', expect.objectContaining({ operation: 'handoff' }), expect.anything());
});

it.each(reasons)('renders no Advanced link or option for the %s reason', async (reason) => {
  host(makeSnapshot(intentId, { state: 'Failed', reason, nextAction: 'Retry', questions: [] }));
  renderReview();
  await expectNoAdvanced();
});

it.each(blockers)('renders no Advanced link or option for the %s recovery blocker', async (kind) => {
  host(makeSnapshot(intentId, {
    state: 'SimplifiedRecovery', reason: 'MappingReviewRequired', nextAction: 'ResolveLocalBlocker',
    simplifiedRecovery: {
      questionLimitReached: true, fullBuildRequired: true, buildScope: 'FullBuildRequired',
      firstBlocker: {
        kind, cadLayerName: 'A-WALL', sourceElementIds: ['A-WALL'], suggestedCategory: 'Walls',
        verificationTask: null, nextAction: 'ConfirmMapping',
      },
      partialExportProposal: null,
    },
  }));
  renderReview();
  await expectNoAdvanced();
});

it('renders no Advanced text in any guided string in either language', async () => {
  const keys = ['guided.failed', 'guided.reviewStuck', 'guided.askAgain', 'guided.noBuildableOutput', 'guided.recovery.stuck',
    'guided.recovery.actionConfirmMapping', 'guided.recovery.actionProvideInfo', 'guided.recovery.excludedContent',
    'guided.buildStartFailed', 'guided.attemptLimitReached', 'guided.budgetGatewayNotReady'];
  for (const language of ['en', 'ar']) {
    await i18n.changeLanguage(language);
    for (const key of keys) expect(i18n.t(key), `${language} ${key}`).not.toMatch(ADVANCED);
  }
  await i18n.changeLanguage('en');
  expect(i18n.exists('guided.handoff')).toBe(false);
  expect(i18n.exists('guided.needsAdvanced')).toBe(false);
});
