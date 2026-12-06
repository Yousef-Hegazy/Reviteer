import '@/shared/i18n/i18n';
import i18n from '@/shared/i18n/i18n';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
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
const firstAnswerRecords = [makeRecord(questions[0], 'Resolved', 'verify'), makeRecord(questions[1])];

let originalScrollIntoView: typeof HTMLElement.prototype.scrollIntoView;
const scrolledElements = new Set<Element>();

function renderReview() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <GuidedReview t={i18n.getFixedT('en')} language="en" connected ready inputKey="input-key"
        revision={4} canPrepare preparing={false} hasDrawing prepare={vi.fn()}
        onReview={vi.fn()} />
    </QueryClientProvider>,
  );
}

function setIntent() {
  useGuidedSession.getState().setIntent({
    id: 'intent-answer-flow',
    revision: 4,
    provider: { providerKind: 'PersonalDeepSeek', modelId: 'deepseek-chat' },
  });
}

function mockSignedOutStatus() {
  return { signedIn: false, entitled: false, deviceHashPrefix: 'a1b2c3d4e5f6' };
}

beforeEach(async () => {
  originalScrollIntoView = HTMLElement.prototype.scrollIntoView;
  scrolledElements.clear();
  Object.defineProperty(HTMLElement.prototype, 'scrollIntoView', {
    configurable: true,
    value: function (this: HTMLElement) { scrolledElements.add(this); },
  });
  await i18n.changeLanguage('en');
  useGuidedSession.getState().setIntent(null);
  useAccountSheetStore.getState().setOpen(false);
  useAccountSheetStore.getState().clearResumeSend();
});

afterEach(() => {
  vi.restoreAllMocks();
  if (originalScrollIntoView) {
    Object.defineProperty(HTMLElement.prototype, 'scrollIntoView', {
      configurable: true,
      value: originalScrollIntoView,
    });
  } else {
    Reflect.deleteProperty(HTMLElement.prototype, 'scrollIntoView');
  }
});

it('keeps dependent questions hidden until the host accepts their prerequisite answer', async () => {
  let accepted = false;
  const intentId = 'intent-answer-flow';
  vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method, payload) => {
    if (method === 'auth.status') return mockSignedOutStatus();
    const operation = (payload as { operation?: string }).operation;
    if (operation === 'snapshot') {
      return accepted
        ? makeSnapshot(intentId, { sequence: 2, questions: firstAnswerRecords, state: 'AwaitingAnswer' })
        : makeSnapshot(intentId, { questions: openQuestionRecords });
    }
    if (operation === 'answer') {
      accepted = true;
      return makeAnswerResponse(makeSnapshot(intentId, { sequence: 2, questions: firstAnswerRecords, state: 'AwaitingAnswer' }));
    }
    return makeSnapshot(intentId);
  });
  setIntent();

  renderReview();

  expect(await screen.findByRole('heading', { name: 'Question 1?' })).toBeInTheDocument();
  expect(screen.queryByRole('heading', { name: 'Question 2?' })).not.toBeInTheDocument();
  fireEvent.click(screen.getByRole('radio', { name: /Verify/ }));
  fireEvent.click(screen.getByRole('button', { name: 'Submit answer' }));
  expect(await screen.findByRole('heading', { name: 'Question 2?' })).toBeInTheDocument();
});

it('advances a four-question batch one submit at a time, then shows recovery without Send', async () => {
  const intentId = 'intent-four-submit-batch';
  const batch = [1, 2, 3, 4].map((order) => makeRecord(makeQuestion(order)));
  const answerPayloads: Array<{ questionId: string }> = [];
  let sequence = 1;
  let latest = makeSnapshot(intentId, { questions: batch });
  const invoke = vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method, payload) => {
    if (method === 'auth.status') return mockSignedOutStatus();
    const operation = (payload as { operation?: string }).operation;
    if (operation === 'snapshot') return latest;
    if (operation === 'answer') {
      const answer = payload as { questionId: string; optionId: string };
      answerPayloads.push(answer);
      const questionsAfterAnswer = latest.questions.map((record) => record.question.id === answer.questionId
        ? makeRecord(record.question, 'Resolved', answer.optionId)
        : record);
      sequence += 1;
      const finished = questionsAfterAnswer.every((record) => record.chosenOptionId);
      latest = makeSnapshot(intentId, {
        sequence,
        state: finished ? 'AdvancedRequired' : 'AwaitingAnswer',
        reason: finished ? 'NoBuildableOutput' : 'QuestionsAvailable',
        nextAction: finished ? 'ReviewInAdvanced' : 'AnswerQuestion',
        questions: questionsAfterAnswer,
      });
      return makeAnswerResponse(latest);
    }
    return latest;
  });
  useGuidedSession.getState().setIntent({
    id: intentId,
    revision: 4,
    provider: { providerKind: 'PersonalDeepSeek', modelId: 'deepseek-chat' },
  });

  renderReview();

  for (let index = 1; index <= 4; index += 1) {
    const questionHeading = await screen.findByRole('heading', { name: `Question ${index}?` });
    expect(questionHeading).toBeInTheDocument();
    expect(screen.getAllByRole('heading', { name: /^Question \d+\?$/ })).toHaveLength(1);
    fireEvent.click(screen.getByRole('radio', { name: /Verify/ }));
    fireEvent.click(screen.getByRole('button', { name: 'Submit answer' }));
    if (index < 4) {
      expect(await screen.findByRole('heading', { name: `Question ${index + 1}?` })).toBeInTheDocument();
    }
  }

  expect(await screen.findByRole('button', { name: 'Continue in Advanced' })).toBeInTheDocument();
  expect(await screen.findByText(/No validated buildable Revit output/i)).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'Send' })).not.toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'Build in Revit' })).not.toBeInTheDocument();
  expect(answerPayloads).toHaveLength(4);
  expect(invoke).not.toHaveBeenCalledWith('ai.guidedQuestions',
    expect.objectContaining({ operation: 'run' }), expect.any(Number));
});

it('renders the host-normalized label for a verified mapping effect verbatim', async () => {
  const verifiedLabel = 'Keep the host-confirmed Office Wall Type';
  vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
    if (method === 'auth.status') return mockSignedOutStatus();
    return makeSnapshot('intent-answer-flow', {
      questions: [makeRecord(makeQuestion(1, [], verifiedLabel))],
    });
  });
  setIntent();

  renderReview();

  expect(await screen.findByRole('radio', { name: new RegExp(verifiedLabel) })).toBeInTheDocument();
});

it('moves a host-accepted answer into read-only history and replaces the active card', async () => {
  let accepted = false;
  const intentId = 'intent-answer-flow';
  vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method, payload) => {
    if (method === 'auth.status') return mockSignedOutStatus();
    const operation = (payload as { operation?: string }).operation;
    if (operation === 'snapshot') {
      return accepted
        ? makeSnapshot(intentId, { sequence: 2, questions: firstAnswerRecords, state: 'AwaitingAnswer' })
        : makeSnapshot(intentId, { questions: openQuestionRecords });
    }
    if (operation === 'answer') {
      accepted = true;
      return makeAnswerResponse(makeSnapshot(intentId, { sequence: 2, questions: firstAnswerRecords, state: 'AwaitingAnswer' }));
    }
    return makeSnapshot(intentId);
  });
  setIntent();

  renderReview();
  fireEvent.click(await screen.findByRole('radio', { name: /Verify/ }));
  fireEvent.click(screen.getByRole('button', { name: 'Submit answer' }));

  fireEvent.click(await screen.findByRole('button', { name: /Answered questions/ }));
  const history = await screen.findByRole('region', { name: /Answered questions/ });
  expect(within(history).getByText('Question 1?')).toBeInTheDocument();
  expect(within(history).getByText('Verify')).toBeInTheDocument();
  expect(within(history).queryByRole('radio')).not.toBeInTheDocument();
  expect(await screen.findByRole('heading', { name: 'Question 2?' })).toBeInTheDocument();
  expect(screen.getAllByRole('button', { name: 'Submit answer' })).toHaveLength(1);
});

it('focuses the next eligible question and scrolls its next action into view', async () => {
  let accepted = false;
  const intentId = 'intent-answer-flow';
  vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method, payload) => {
    if (method === 'auth.status') return mockSignedOutStatus();
    const operation = (payload as { operation?: string }).operation;
    if (operation === 'snapshot') {
      return accepted
        ? makeSnapshot(intentId, { sequence: 2, questions: firstAnswerRecords, state: 'AwaitingAnswer' })
        : makeSnapshot(intentId, { questions: openQuestionRecords });
    }
    if (operation === 'answer') {
      accepted = true;
      return makeAnswerResponse(makeSnapshot(intentId, { sequence: 2, questions: firstAnswerRecords, state: 'AwaitingAnswer' }));
    }
    return makeSnapshot(intentId);
  });
  setIntent();

  renderReview();

  fireEvent.click(await screen.findByRole('radio', { name: /Verify/ }));
  fireEvent.click(screen.getByRole('button', { name: 'Submit answer' }));
  const nextQuestion = await screen.findByRole('heading', { name: 'Question 2?' });
  const nextAction = screen.getByRole('button', { name: 'Submit answer' });
  await waitFor(() => expect(document.activeElement).toBe(nextQuestion));
  expect(scrolledElements.has(nextAction)).toBe(true);
});

it('scrolls the next eligible answer action into view after host state loads', async () => {
  let accepted = false;
  const intentId = 'intent-answer-flow';
  vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method, payload) => {
    if (method === 'auth.status') return mockSignedOutStatus();
    const operation = (payload as { operation?: string }).operation;
    if (operation === 'snapshot') {
      return accepted
        ? makeSnapshot(intentId, { sequence: 2, questions: firstAnswerRecords, state: 'AwaitingAnswer' })
        : makeSnapshot(intentId, { questions: openQuestionRecords });
    }
    if (operation === 'answer') {
      accepted = true;
      return makeAnswerResponse(makeSnapshot(intentId, { sequence: 2, questions: firstAnswerRecords, state: 'AwaitingAnswer' }));
    }
    return makeSnapshot(intentId);
  });
  setIntent();

  renderReview();

  fireEvent.click(await screen.findByRole('radio', { name: /Verify/ }));
  fireEvent.click(screen.getByRole('button', { name: 'Submit answer' }));
  const nextQuestion = await screen.findByRole('heading', { name: 'Question 2?' });
  const nextAction = screen.getByRole('button', { name: 'Submit answer' });
  await waitFor(() => expect(scrolledElements.has(nextAction)).toBe(true));
  expect(nextQuestion).toBeInTheDocument();
});

it('preserves the selected option and allows retry when answer submission fails', async () => {
  vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method, payload) => {
    if (method === 'auth.status') return mockSignedOutStatus();
    const operation = (payload as { operation?: string }).operation;
    if (operation === 'snapshot') return makeSnapshot('intent-answer-flow', {
      questions: [openQuestionRecords[0]],
    });
    if (operation === 'answer') return makeAnswerResponse(
      makeSnapshot('intent-answer-flow', { questions: [openQuestionRecords[0]] }),
      { accepted: false, rejectionReason: 'EvidenceRequired' },
    );
    return makeSnapshot('intent-answer-flow');
  });
  setIntent();

  renderReview();

  const selected = await screen.findByRole('radio', { name: /Verify/ });
  fireEvent.click(selected);
  fireEvent.click(screen.getByRole('button', { name: 'Submit answer' }));

  expect(await screen.findByRole('alert')).toHaveTextContent(/could not/i);
  expect(selected).toBeChecked();
  expect(screen.getByRole('button', { name: 'Submit answer' })).toBeEnabled();
});

it('reuses the answer operation id when retrying after an ambiguous transport failure', async () => {
  const answerPayloads: Array<{ operationId?: string }> = [];
  let failFirstAttempt = true;
  vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method, payload) => {
    if (method === 'auth.status') return mockSignedOutStatus();
    const operation = (payload as { operation?: string }).operation;
    if (operation === 'snapshot') {
      return makeSnapshot('intent-answer-flow', { questions: [openQuestionRecords[0]] });
    }
    if (operation === 'answer') {
      answerPayloads.push(payload as { operationId?: string });
      if (failFirstAttempt) {
        failFirstAttempt = false;
        throw new Error('connection lost after submit');
      }
      return makeAnswerResponse(makeSnapshot('intent-answer-flow', {
        sequence: 2,
        state: 'Checking',
        nextAction: 'ContinueCheck',
        questions: [makeRecord(questions[0], 'Resolved', 'verify')],
      }));
    }
    return makeSnapshot('intent-answer-flow');
  });
  setIntent();

  renderReview();

  fireEvent.click(await screen.findByRole('radio', { name: /Verify/ }));
  fireEvent.click(screen.getByRole('button', { name: 'Submit answer' }));
  expect(await screen.findByRole('alert')).toBeInTheDocument();
  expect(screen.getByRole('radio', { name: /Verify/ })).toBeChecked();

  fireEvent.click(screen.getByRole('button', { name: 'Submit answer' }));
  expect(await screen.findByRole('status')).toHaveTextContent(/checking/i);
  expect(answerPayloads).toHaveLength(2);
  expect(answerPayloads[0].operationId).toBeTruthy();
  expect(answerPayloads[1].operationId).toBe(answerPayloads[0].operationId);
});

it('refreshes host status before retrying an ambiguous run with the same operation id', async () => {
  const runOperationIds: Array<string | undefined> = [];
  let failedFirstRun = false;
  vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method, payload) => {
    if (method === 'auth.status') {
      return { signedIn: true, entitled: true, remainingJobs: 3, deviceHashPrefix: 'a1b2c3d4e5f6' };
    }
    const operation = (payload as { operation?: string }).operation;
    if (operation === 'snapshot' || operation === 'prepare') {
      return makeSnapshot('intent-managed-run-retry', {
        state: 'Preparing',
        reason: 'None',
        nextAction: 'ContinueCheck',
        budget: { status: 'Admitted', estimatedMicroUsd: 2_500, remainingJobs: 3, refusalCode: null },
      });
    }
    if (operation === 'run') {
      runOperationIds.push((payload as { operationId?: string }).operationId);
      if (!failedFirstRun) {
        failedFirstRun = true;
        throw new Error('connection lost after dispatch');
      }
      return makeSnapshot('intent-managed-run-retry', {
        sequence: 2,
        state: 'AdvancedRequired',
        reason: 'NoBuildableOutput',
        nextAction: 'ReviewInAdvanced',
        questions: [],
        budget: { status: 'Admitted', estimatedMicroUsd: 2_500, remainingJobs: 3, refusalCode: null },
      });
    }
    return makeSnapshot('intent-managed-run-retry');
  });
  useGuidedSession.getState().setIntent({
    id: 'intent-managed-run-retry',
    revision: 4,
    provider: { providerKind: 'ManagedDeepSeek', modelId: 'deepseek-chat' },
  });

  renderReview();

  fireEvent.click(await screen.findByRole('button', { name: 'Run AI review' }));
  expect(await screen.findByRole('button', { name: 'Check status' })).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'Run AI review' })).not.toBeInTheDocument();

  fireEvent.click(screen.getByRole('button', { name: 'Check status' }));
  fireEvent.click(await screen.findByRole('button', { name: 'Run AI review' }));

  expect(await screen.findByRole('button', { name: 'Continue in Advanced' })).toBeInTheDocument();
  expect(runOperationIds).toHaveLength(2);
  expect(runOperationIds[0]).toBeTruthy();
  expect(runOperationIds[1]).toBe(runOperationIds[0]);
});

it('ignores out-of-order progress and run responses for the same intent', async () => {
  const intentId = 'intent-progress-order';
  let resolveRun: ((snapshot: ReturnType<typeof makeSnapshot>) => void) | undefined;
  let listener: Parameters<typeof photinoBridge.subscribe>[0] | undefined;
  const staleQuestion = makeRecord(makeQuestion(1));
  vi.spyOn(photinoBridge, 'subscribe').mockImplementation((callback) => {
    listener = callback;
    return () => undefined;
  });
  vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method, payload) => {
    if (method === 'auth.status') return mockSignedOutStatus();
    const operation = (payload as { operation?: string }).operation;
    if (operation === 'snapshot') {
      return makeSnapshot(intentId, {
        sequence: 5,
        state: 'Preparing',
        reason: 'None',
        nextAction: 'ContinueCheck',
      });
    }
    if (operation === 'run') {
      return new Promise((resolve) => { resolveRun = resolve; });
    }
    return makeSnapshot(intentId);
  });
  useGuidedSession.getState().setIntent({
    id: intentId,
    revision: 4,
    provider: { providerKind: 'PersonalDeepSeek', modelId: 'deepseek-chat' },
  });

  renderReview();
  fireEvent.click(await screen.findByRole('button', { name: 'Run AI review' }));
  await waitFor(() => expect(listener).toBeDefined());

  const checking = makeSnapshot(intentId, {
    sequence: 7,
    state: 'Checking',
    reason: 'None',
    nextAction: 'ContinueCheck',
  });
  const stale = makeSnapshot(intentId, {
    sequence: 6,
    state: 'AwaitingAnswer',
    nextAction: 'AnswerQuestion',
    questions: [staleQuestion],
  });
  act(() => listener?.({
    id: 'progress-newer',
    ok: true,
    payloadJson: JSON.stringify({ method: 'ai.guidedQuestions', intentId, snapshot: checking }),
  }));
  expect(await screen.findByText(/Checking the answers against the current drawing/i)).toBeInTheDocument();
  act(() => listener?.({
    id: 'progress-older',
    ok: true,
    payloadJson: JSON.stringify({ method: 'ai.guidedQuestions', intentId, snapshot: stale }),
  }));

  await act(async () => {
    resolveRun?.(stale);
  });
  expect(screen.getByText(/Checking the answers against the current drawing/i)).toBeInTheDocument();
  expect(screen.queryByRole('heading', { name: 'Question 1?' })).not.toBeInTheDocument();
});
