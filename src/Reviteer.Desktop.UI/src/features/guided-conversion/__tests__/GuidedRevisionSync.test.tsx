import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, renderHook, waitFor } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import { useGuidedQuestions, useGuidedSession } from '@/features/guided-conversion/api/useGuidedQuestions';
import { deriveGuidedStage } from '@/features/guided-conversion/hooks/useGuidedStage';
import { getConversionInputKey } from '@/features/project-import/api/projectImportIpc';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import { photinoBridge } from '@/shared/bridge/photinoBridge';
import { makeAnswerResponse, makeQuestion, makeRecord, makeSnapshot } from './guidedTestFixtures';

const intentId = 'intent-revision-sync';
const provider = { providerKind: 'PersonalDeepSeek', modelId: 'deepseek-chat' } as const;
const question = makeQuestion(1);

const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });

function wrapper({ children }: { children: ReactNode }) {
  return <QueryClientProvider client={client}>{children}</QueryClientProvider>;
}

beforeEach(() => {
  client.clear();
  useProjectImportStore.setState({ validatedInputKey: 'key', hostPreviewRevision: 4, jobStatus: 'idle' });
  useGuidedSession.getState().setIntent({ id: intentId, revision: 4, provider });
});

afterEach(() => {
  vi.restoreAllMocks();
  useGuidedSession.getState().setIntent(null);
});

it('keeps the stage current when the host bumps the revision while applying an answer', async () => {
  let bumped = false;
  vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (_method, payload) => {
    const operation = (payload as { operation?: string }).operation;
    if (operation === 'answer') {
      bumped = true;
      return makeAnswerResponse(makeSnapshot(intentId, {
        sequence: 2, previewRevision: 5, questions: [makeRecord(question, 'Resolved', 'exclude')],
      }));
    }
    return makeSnapshot(intentId, bumped
      ? { sequence: 2, previewRevision: 5, questions: [makeRecord(question, 'Resolved', 'exclude')] }
      : { questions: [makeRecord(question)] });
  });
  const { result } = renderHook(() => useGuidedQuestions(useGuidedSession.getState().intent), { wrapper });
  await waitFor(() => expect(result.current.hostSnapshot.data).toBeDefined());

  await act(async () => {
    await result.current.answer.mutateAsync({ questionId: question.id, optionId: 'exclude' });
  });

  await waitFor(() => expect(result.current.hostSnapshot.data?.previewRevision).toBe(5));
  const state = useProjectImportStore.getState();
  const intent = useGuidedSession.getState().intent!;
  expect(state.hostPreviewRevision).toBe(5);
  expect(intent.revision).toBe(5);
  const stage = deriveGuidedStage({
    intent, snapshot: result.current.hostSnapshot.data, revision: state.hostPreviewRevision ?? -1,
    answerPending: false, busy: false, connected: true, ready: true, runNeedsRefresh: false, isFetching: false,
    hasMutationError: false, jobId: null, jobStatus: 'idle', trackedBuildJobId: null, completedBuildEvidence: null,
  });
  expect(stage.stale).toBe(false);
});

it('does not adopt a revision from a snapshot that is no longer current', async () => {
  vi.spyOn(photinoBridge, 'invoke').mockResolvedValue(
    makeSnapshot(intentId, { previewRevision: 9, current: false }));
  const { result } = renderHook(() => useGuidedQuestions(useGuidedSession.getState().intent), { wrapper });
  await waitFor(() => expect(result.current.hostSnapshot.data).toBeDefined());
  expect(useProjectImportStore.getState().hostPreviewRevision).toBe(4);
  expect(useGuidedSession.getState().intent?.revision).toBe(4);
});

it('treats the output path as a build parameter, not a conversion input', () => {
  const base = { cadPaths: ['a.dwg'], profilePath: 'p.json', templatePath: 't.rte' };
  expect(getConversionInputKey({ ...base, outputPath: 'x/one.rvt' } as never))
    .toBe(getConversionInputKey({ ...base, outputPath: 'y/two.rvt' } as never));
});

it('keeps the validated preview when only the output path changes', async () => {
  vi.spyOn(photinoBridge, 'invoke').mockResolvedValue(true);
  const before = useProjectImportStore.getState().outputPath;
  useProjectImportStore.getState().setOutputPath('other/Model_2.rvt', null, false);
  const state = useProjectImportStore.getState();
  expect(state.outputPath).toBe('other/Model_2.rvt');
  expect(state.outputPath).not.toBe(before);
  expect(state.validatedInputKey).toBe('key');
  expect(state.hostPreviewRevision).toBe(4);
  await waitFor(() => expect(photinoBridge.invoke).toHaveBeenCalledWith(
    'conversion.setOutputPath', { outputPath: 'other/Model_2.rvt' }, expect.any(Number)));
});
