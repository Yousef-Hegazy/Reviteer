import '@/shared/i18n/i18n';
import i18n from '@/shared/i18n/i18n';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { useEffect } from 'react';
import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import { useAccountSheetStore } from '@/features/account/api/useAccountSession';
import { useGuidedSession, type GuidedProvider } from '@/features/guided-conversion/api/useGuidedQuestions';
import { GuidedReview } from '@/features/guided-conversion/components/GuidedReview';
import { photinoBridge } from '@/shared/bridge/photinoBridge';
import { makeAnswerResponse, makeQuestion, makeRecord, makeSnapshot } from './guidedTestFixtures';

vi.mock('@/features/guided-conversion/components/GuidedProviderFields', () => ({
  GuidedProviderFields: ({ onSelection }: { onSelection: (provider: GuidedProvider) => void }) => {
    useEffect(() => {
      onSelection({ providerKind: 'PersonalDeepSeek', modelId: 'deepseek-chat' });
    }, [onSelection]);
    return null;
  },
}));

const questions = [makeQuestion(1), makeQuestion(2, ['decision-q-1'])];
const openQuestionRecords = questions.map((item) => makeRecord(item));

function renderReview() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <GuidedReview t={i18n.getFixedT('en')} language="en" connected ready
        revision={4} canPrepare preparing={false} hasDrawing prepare={vi.fn()}
        onReview={vi.fn()} />
    </QueryClientProvider>,
  );
}

function mockSignedOutStatus() {
  return { signedIn: false, entitled: false, deviceHashPrefix: 'a1b2c3d4e5f6' };
}

beforeEach(async () => {
  await i18n.changeLanguage('en');
  useGuidedSession.getState().setIntent(null);
  useAccountSheetStore.getState().setOpen(false);
  useAccountSheetStore.getState().clearResumeSend();
});

afterEach(() => vi.restoreAllMocks());

it('continues polling after one accepted answer until the next eligible question arrives', async () => {
  const intentId = 'intent-answer-polls-checking';
  const resolvedFirst = makeRecord(questions[0], 'Resolved', 'verify');
  const checking = makeSnapshot(intentId, {
    sequence: 2,
    state: 'Checking',
    reason: 'None',
    nextAction: 'ContinueCheck',
    questions: [resolvedFirst, makeRecord(questions[1])],
  });
  const nextQuestion = makeSnapshot(intentId, {
    sequence: 3,
    state: 'AwaitingAnswer',
    reason: 'QuestionsAvailable',
    nextAction: 'AnswerQuestion',
    questions: [resolvedFirst, makeRecord(questions[1])],
  });
  let accepted = false;
  let continuationSnapshots = 0;
  let answerCalls = 0;
  const invoke = vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method, payload) => {
    if (method === 'auth.status') return mockSignedOutStatus();
    const operation = (payload as { operation?: string }).operation;
    if (operation === 'snapshot') {
      if (!accepted) return makeSnapshot(intentId, { questions: openQuestionRecords });
      continuationSnapshots += 1;
      return continuationSnapshots === 1 ? checking : nextQuestion;
    }
    if (operation === 'answer') {
      answerCalls += 1;
      accepted = true;
      return makeAnswerResponse(checking);
    }
    return makeSnapshot(intentId);
  });
  useGuidedSession.getState().setIntent({
    id: intentId,
    revision: 4,
    provider: { providerKind: 'PersonalDeepSeek', modelId: 'deepseek-chat' },
  });

  renderReview();

  fireEvent.click(await screen.findByRole('radio', { name: /Verify/ }));
  fireEvent.click(screen.getByRole('button', { name: 'Submit answer' }));

  expect(await screen.findByText(/Checking the answers against the current drawing/i)).toBeInTheDocument();
  await waitFor(() => expect(continuationSnapshots).toBeGreaterThan(0));
  expect(await screen.findByRole('heading', { name: 'Question 2?' }, { timeout: 3_000 }))
    .toBeInTheDocument();
  expect(answerCalls).toBe(1);
  expect(continuationSnapshots).toBeGreaterThanOrEqual(2);
  expect(screen.getAllByRole('button', { name: 'Submit answer' })).toHaveLength(1);
  expect(screen.queryByRole('button', { name: 'Send' })).not.toBeInTheDocument();
  expect(invoke).not.toHaveBeenCalledWith('ai.guidedQuestions',
    expect.objectContaining({ operation: 'run' }), expect.any(Number));
});

it('refreshes a Checking snapshot after answer failure and preserves the selected option', async () => {
  const intentId = 'intent-answer-check-recovery';
  let listener: Parameters<typeof photinoBridge.subscribe>[0] | undefined;
  let snapshotCalls = 0;
  const answerPayloads: Array<{ operationId?: string }> = [];
  const resolved = makeRecord(questions[0], 'Resolved', 'verify');
  const checking = makeSnapshot(intentId, {
    sequence: 2,
    state: 'Checking',
    nextAction: 'ContinueCheck',
    questions: [resolved],
  });
  vi.spyOn(photinoBridge, 'subscribe').mockImplementation((callback) => {
    listener = callback;
    return () => undefined;
  });
  vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method, payload) => {
    if (method === 'auth.status') return mockSignedOutStatus();
    const operation = (payload as { operation?: string }).operation;
    if (operation === 'snapshot') {
      snapshotCalls += 1;
      return snapshotCalls === 1
        ? makeSnapshot(intentId, { questions: openQuestionRecords })
        : makeSnapshot(intentId, { sequence: 3, questions: openQuestionRecords });
    }
    if (operation === 'answer') {
      answerPayloads.push(payload as { operationId?: string });
      if (answerPayloads.length === 1) {
        listener?.({
          id: 'progress-checking-before-answer-error',
          ok: true,
          payloadJson: JSON.stringify({ method: 'ai.guidedQuestions', intentId, snapshot: checking }),
        });
        throw new Error('connection lost after host began checking');
      }
      return makeAnswerResponse(makeSnapshot(intentId, {
        sequence: 4,
        state: 'Checking',
        nextAction: 'ContinueCheck',
        questions: [resolved],
      }));
    }
    return makeSnapshot(intentId);
  });
  useGuidedSession.getState().setIntent({
    id: intentId,
    revision: 4,
    provider: { providerKind: 'PersonalDeepSeek', modelId: 'deepseek-chat' },
  });

  renderReview();

  fireEvent.click(await screen.findByRole('radio', { name: /Verify/ }));
  fireEvent.click(screen.getByRole('button', { name: 'Submit answer' }));
  expect(await screen.findByText(/Checking the answers against the current drawing/i)).toBeInTheDocument();
  fireEvent.click(await screen.findByRole('button', { name: 'Check status' }));

  const retryChoice = await screen.findByRole('radio', { name: /Verify/ });
  expect(retryChoice).toBeChecked();
  fireEvent.click(screen.getByRole('button', { name: 'Submit answer' }));
  expect(await screen.findByText(/Checking the answers against the current drawing/i)).toBeInTheDocument();
  expect(answerPayloads).toHaveLength(2);
  expect(answerPayloads[1].operationId).toBe(answerPayloads[0].operationId);
});
