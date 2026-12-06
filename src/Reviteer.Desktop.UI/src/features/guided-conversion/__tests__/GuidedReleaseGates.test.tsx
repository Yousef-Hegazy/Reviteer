import '@/shared/i18n/i18n';
import i18n from '@/shared/i18n/i18n';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { useEffect } from 'react';
import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import { useAccountSheetStore } from '@/features/account/api/useAccountSession';
import { useGuidedSession, type GuidedProvider } from '@/features/guided-conversion/api/useGuidedQuestions';
import { GuidedReview } from '@/features/guided-conversion/components/GuidedReview';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import { photinoBridge } from '@/shared/bridge/photinoBridge';
import { makeAnswerResponse, makeQuestion, makeRecord, makeSnapshot } from './guidedTestFixtures';

vi.mock('@/features/guided-conversion/components/GuidedProviderFields', () => ({
  GuidedProviderFields: ({ onSelection }: { onSelection: (provider: GuidedProvider) => void }) => {
    useEffect(() => {
      onSelection({ providerKind: 'ManagedDeepSeek', modelId: 'deepseek-chat' });
    }, [onSelection]);
    return null;
  },
}));

function renderReview(prepare: () => Promise<{ ok: true; revision: number } | { ok: false; error?: string }>) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const rendered = render(
    <QueryClientProvider client={client}>
      <GuidedReview t={i18n.getFixedT('en')} language="en" connected ready
        revision={4} canPrepare preparing={false} hasDrawing prepare={prepare} onReview={vi.fn()} />
    </QueryClientProvider>,
  );
  return { ...rendered, client };
}

function mockSignedOutStatus() {
  return { signedIn: false, entitled: false, deviceHashPrefix: 'a1b2c3d4e5f6' };
}

beforeEach(async () => {
  await i18n.changeLanguage('en');
  useGuidedSession.getState().setIntent(null);
  useAccountSheetStore.getState().setOpen(false);
  useAccountSheetStore.getState().clearResumeSend();
  useProjectImportStore.setState({ jobId: null, jobStatus: 'idle', lastResult: null });
});

afterEach(() => vi.restoreAllMocks());

it('shows one active card for a four-question batch', async () => {
  const intentId = 'intent-four-card-batch';
  const batch = [1, 2, 3, 4].map((order) => makeRecord(makeQuestion(order)));
  useGuidedSession.getState().setIntent({
    id: intentId,
    revision: 4,
    provider: { providerKind: 'PersonalDeepSeek', modelId: 'deepseek-chat' },
  });
  vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
    if (method === 'auth.status') return mockSignedOutStatus();
    return makeSnapshot(intentId, { questions: batch });
  });

  renderReview(vi.fn().mockResolvedValue({ ok: true, revision: 4 }));

  expect(await screen.findByRole('heading', { name: 'Question 1?' })).toBeInTheDocument();
  expect(screen.getAllByRole('heading', { level: 3 })).toHaveLength(1);
  expect(screen.getAllByRole('button', { name: 'Submit answer' })).toHaveLength(1);
});

it('submits an answer once and does not reveal a second Send while the host continues checking', async () => {
  const intentId = 'intent-answer-continuation';
  const activeQuestion = makeQuestion(1);
  const checkingSnapshot = makeSnapshot(intentId, {
    sequence: 2,
    state: 'Checking',
    reason: 'None',
    nextAction: 'ContinueCheck',
    questions: [makeRecord(activeQuestion, 'Resolved', 'verify')],
  });
  const invoke = vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method, payload) => {
    if (method === 'auth.status') return mockSignedOutStatus();
    const operation = (payload as { operation?: string }).operation;
    if (operation === 'snapshot') {
      return makeSnapshot(intentId, { questions: [makeRecord(activeQuestion)] });
    }
    if (operation === 'answer') {
      return makeAnswerResponse(checkingSnapshot);
    }
    return makeSnapshot(intentId);
  });
  useGuidedSession.getState().setIntent({
    id: intentId,
    revision: 4,
    provider: { providerKind: 'PersonalDeepSeek', modelId: 'deepseek-chat' },
  });

  renderReview(vi.fn().mockResolvedValue({ ok: true, revision: 4 }));

  fireEvent.click(await screen.findByRole('radio', { name: /Verify/ }));
  fireEvent.click(screen.getByRole('button', { name: 'Submit answer' }));
  expect(await screen.findByRole('status')).toHaveTextContent(/checking/i);

  expect(invoke).toHaveBeenCalledWith('ai.guidedQuestions',
    expect.objectContaining({
      operation: 'answer',
      intentId,
      questionId: 'q-1',
      cardRevision: 1,
      optionId: 'verify',
      operationId: expect.any(String),
    }), 600_000);
  expect(invoke).not.toHaveBeenCalledWith('ai.guidedQuestions',
    expect.objectContaining({ operation: 'run' }), 600_000);
  expect(screen.queryByRole('button', { name: 'Send' })).not.toBeInTheDocument();
  expect(await screen.findByRole('status')).toHaveTextContent(/checking/i);
});

it('shows blockers and handoff, without Review conversion, for an empty questions-only completion', async () => {
  useGuidedSession.getState().setIntent({
    id: 'intent-questions-only',
    revision: 4,
    provider: { providerKind: 'PersonalDeepSeek', modelId: 'deepseek-chat' },
  });
  vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
    if (method === 'auth.status') return mockSignedOutStatus();
    return makeSnapshot('intent-questions-only', {
      state: 'AdvancedRequired',
      nextAction: 'ReviewInAdvanced',
      reason: 'NoBuildableOutput',
      questions: [],
      buildPlan: { previewRevision: 4, buildableGeometryCount: 0, excludedElementCount: 0,
        defaultedItemCount: 0, unresolvedItemCount: 0, missingCategories: [],
        partialExportAvailable: false, outputExists: false, validated: false, builtCategories: [],
        mappingSource: 'Unknown', verifiedProfileMappingCount: 0, verifiedOverrideMappingCount: 0 },
    });
  });

  renderReview(vi.fn().mockResolvedValue({ ok: true, revision: 4 }));

  expect(await screen.findByText(/No validated buildable Revit output/i)).toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Continue in Advanced' })).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'Review conversion' })).not.toBeInTheDocument();
});

it('shows the host-validated buildable plan before exposing Review conversion', async () => {
  useGuidedSession.getState().setIntent({
    id: 'intent-review-plan',
    revision: 4,
    provider: { providerKind: 'PersonalDeepSeek', modelId: 'deepseek-chat' },
  });
  vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
    if (method === 'auth.status') return mockSignedOutStatus();
    return makeSnapshot('intent-review-plan', {
      state: 'ReadyForApproval',
      reason: 'ReviewReady',
      nextAction: 'ApproveBuild',
      hasNewerState: true,
      buildPlan: {
        previewRevision: 4,
        buildableGeometryCount: 12,
        excludedElementCount: 3,
        defaultedItemCount: 1,
        unresolvedItemCount: 0,
        missingCategories: [],
        partialExportAvailable: false,
        outputExists: false,
        validated: true,
        builtCategories: ['Walls', 'Openings'],
        mappingSource: 'ExistingProfileRulesAndReviewedOverrides',
        verifiedProfileMappingCount: 2,
        verifiedOverrideMappingCount: 1,
      },
    });
  });

  renderReview(vi.fn().mockResolvedValue({ ok: true, revision: 4 }));

  expect(await screen.findByText('Buildable elements')).toBeInTheDocument();
  expect(screen.getByText('12')).toBeInTheDocument();
  expect(screen.getByText('Walls')).toBeInTheDocument();
  expect(screen.getByText('Openings')).toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Review conversion' })).toBeEnabled();
  expect((useGuidedSession.getState() as unknown as { reviewApprovalEvidence?: unknown }).reviewApprovalEvidence)
    .toEqual({ intentId: 'intent-review-plan', previewRevision: 4, sequence: 1 });
});

it('does not expose Review conversion for an invalid ReadyForApproval snapshot', async () => {
  useGuidedSession.getState().setIntent({
    id: 'intent-invalid-review-plan',
    revision: 4,
    provider: { providerKind: 'PersonalDeepSeek', modelId: 'deepseek-chat' },
  });
  vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
    if (method === 'auth.status') return mockSignedOutStatus();
    return makeSnapshot('intent-invalid-review-plan', {
      state: 'ReadyForApproval',
      reason: 'ReviewReady',
      nextAction: 'ApproveBuild',
      buildPlan: {
        previewRevision: 4,
        buildableGeometryCount: 0,
        excludedElementCount: 0,
        defaultedItemCount: 0,
        unresolvedItemCount: 0,
        missingCategories: [],
        partialExportAvailable: false,
        outputExists: false,
        validated: false,
        builtCategories: [],
        mappingSource: 'Unknown',
        verifiedProfileMappingCount: 0,
        verifiedOverrideMappingCount: 0,
      },
    });
  });

  renderReview(vi.fn().mockResolvedValue({ ok: true, revision: 4 }));

  expect(await screen.findByText('Buildable elements')).toBeInTheDocument();
  expect(await screen.findByRole('button', { name: 'Continue in Advanced' })).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'Review conversion' })).not.toBeInTheDocument();
});

it('shows a managed quote before the user confirms the paid review run', async () => {
  let runCalls = 0;
  const invoke = vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method, payload) => {
    if (method === 'auth.status') {
      return { signedIn: true, entitled: true, remainingJobs: 2, deviceHashPrefix: 'a1b2c3d4e5f6' };
    }
    const operation = (payload as { operation?: string }).operation;
    const intentId = (payload as { intentId?: string }).intentId ?? 'managed-quote-intent';
    if (operation === 'snapshot' || operation === 'prepare') return makeSnapshot(intentId, {
      state: 'Preparing', reason: 'None', nextAction: 'ContinueCheck', questions: [],
      budget: { status: 'Admitted', estimatedMicroUsd: 1_500, remainingJobs: 2, refusalCode: null },
    });
    if (operation === 'run') {
      runCalls += 1;
      return makeSnapshot(intentId, {
        state: 'AdvancedRequired', reason: 'NoBuildableOutput', nextAction: 'ReviewInAdvanced',
        questions: [], budget: { status: 'Admitted', estimatedMicroUsd: 1_500, remainingJobs: 2 },
      });
    }
    return makeSnapshot(intentId);
  });

  renderReview(vi.fn().mockResolvedValue({ ok: true, revision: 4 }));

  await waitFor(() => expect(screen.getByRole('button', { name: 'Send' })).toBeEnabled());
  fireEvent.click(screen.getByRole('button', { name: 'Send' }));
  fireEvent.click(screen.getByRole('button', { name: 'Allow AI review' }));

  expect(await screen.findByText('$0.0015')).toBeInTheDocument();
  expect(invoke).toHaveBeenCalledWith('ai.guidedQuestions',
    expect.objectContaining({ operation: 'prepare' }), 120_000);
  expect(runCalls).toBe(0);
  fireEvent.click(screen.getByRole('button', { name: 'Run AI review' }));
  await waitFor(() => expect(runCalls).toBe(1));
});

it('does not treat a provider-reported buildJobId as a host-accepted Revit job', async () => {
  const invoke = vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method, payload) => {
    if (method === 'auth.status') return mockSignedOutStatus();
    const operation = (payload as { operation?: string }).operation;
    const intentId = (payload as { intentId?: string }).intentId ?? 'intent-provider-job-id';
    if (operation === 'snapshot') return makeSnapshot(intentId, {
      state: 'Preparing', reason: 'None', nextAction: 'ContinueCheck', questions: [],
    });
    if (operation === 'run') return {
      ...makeSnapshot(intentId, {
        state: 'ReadyForApproval', reason: 'ReviewReady', nextAction: 'ApproveBuild',
        questions: [], acceptedBuildJobId: null,
        buildPlan: {
          previewRevision: 4, buildableGeometryCount: 1, excludedElementCount: 0,
          defaultedItemCount: 0, unresolvedItemCount: 0, missingCategories: [],
          partialExportAvailable: false, outputExists: false, validated: true,
          builtCategories: ['Walls'], mappingSource: 'ExistingProfileRules',
          verifiedProfileMappingCount: 1, verifiedOverrideMappingCount: 0,
        },
      }),
      buildJobId: 'provider-job-57',
    };
    return makeSnapshot(intentId);
  });
  useGuidedSession.getState().setIntent({
    id: 'intent-provider-job-id',
    revision: 4,
    provider: { providerKind: 'PersonalDeepSeek', modelId: 'deepseek-chat' },
  });

  renderReview(vi.fn().mockResolvedValue({ ok: true, revision: 4 }));
  fireEvent.click(await screen.findByRole('button', { name: 'Run AI review' }));

  await waitFor(() => expect(invoke).toHaveBeenCalledWith('ai.guidedQuestions',
    expect.objectContaining({ operation: 'run' }), 600_000));
  expect(useProjectImportStore.getState().jobId).toBeNull();
  expect(useProjectImportStore.getState().jobStatus).toBe('idle');
});

it('shows Building in Revit only from the host accepted-build state', async () => {
  useProjectImportStore.setState({ jobId: null, jobStatus: 'idle', lastResult: null });
  useGuidedSession.getState().setIntent({
    id: 'intent-building-state',
    revision: 4,
    provider: { providerKind: 'PersonalDeepSeek', modelId: 'deepseek-chat' },
  });
  vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
    if (method === 'auth.status') return mockSignedOutStatus();
    return makeSnapshot('intent-building-state', {
      state: 'Building',
      reason: 'BuildAccepted',
      nextAction: 'MonitorBuild',
      acceptedBuildJobId: 'host-job-57',
      questions: [],
    });
  });

  renderReview(vi.fn().mockResolvedValue({ ok: true, revision: 4 }));

  expect(await screen.findByText(/Building in Revit/)).toBeInTheDocument();
  expect(useProjectImportStore.getState().jobId).toBe('host-job-57');
  expect(useProjectImportStore.getState().jobStatus).toBe('running');
  expect((useGuidedSession.getState() as unknown as { trackedBuildJobId?: string | null }).trackedBuildJobId)
    .toBe('host-job-57');
});

it('does not attribute an unrelated completed import to the guided build', async () => {
  useGuidedSession.getState().setIntent({
    id: 'intent-saved-state',
    revision: 4,
    provider: { providerKind: 'PersonalDeepSeek', modelId: 'deepseek-chat' },
  });
  useGuidedSession.getState().setTrackedBuildJobId('host-job-57');
  vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
    if (method === 'auth.status') return mockSignedOutStatus();
    return makeSnapshot('intent-saved-state', {
      state: 'Completed',
      reason: 'BuildAccepted',
      nextAction: 'None',
      acceptedBuildJobId: 'host-job-57',
      questions: [],
    });
  });
  useProjectImportStore.setState({
    jobId: null,
    jobStatus: 'completed',
    outcomeKind: 'succeeded',
    outputFileExistsOnDisk: true,
    lastResult: {
      build: {
        succeeded: true,
        outputRvtPath: 'C:\\projects\\model.rvt',
        passes: [],
        warnings: [],
        errors: [],
        elapsedMs: 10,
        outcome: 'Usable',
      },
      warnings: [],
    },
  });

  const { client } = renderReview(vi.fn().mockResolvedValue({ ok: true, revision: 4 }));

  await waitFor(() => expect(client.getQueryData(['guided-questions', 'intent-saved-state']))
    .toMatchObject({ state: 'Completed', acceptedBuildJobId: 'host-job-57' }));
  expect(await screen.findByRole('button', { name: 'Continue in Advanced' })).toBeInTheDocument();
  expect(screen.queryByText(/Model saved/)).not.toBeInTheDocument();
});

it('shows Model saved for the accepted job completion event with a saved RVT', async () => {
  useGuidedSession.getState().setIntent({
    id: 'intent-correlated-saved-state',
    revision: 4,
    provider: { providerKind: 'PersonalDeepSeek', modelId: 'deepseek-chat' },
  });
  useGuidedSession.getState().setTrackedBuildJobId('host-job-57');
  useProjectImportStore.setState({ jobId: 'host-job-57', jobStatus: 'running', lastResult: null });
  vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
    if (method === 'auth.status') return mockSignedOutStatus();
    return makeSnapshot('intent-correlated-saved-state', {
      state: 'Completed',
      reason: 'BuildAccepted',
      nextAction: 'None',
      acceptedBuildJobId: 'host-job-57',
      questions: [],
    });
  });

  const { client } = renderReview(vi.fn().mockResolvedValue({ ok: true, revision: 4 }));

  await waitFor(() => expect(client.getQueryData(['guided-questions', 'intent-correlated-saved-state']))
    .toMatchObject({ state: 'Completed', acceptedBuildJobId: 'host-job-57' }));

  act(() => useProjectImportStore.setState({
    jobId: null,
    jobStatus: 'completed',
    outcomeKind: 'succeeded',
    outputFileExistsOnDisk: null,
    lastResult: {
      build: {
        succeeded: true,
        outputRvtPath: 'C:\\projects\\guided-model.rvt',
        passes: [],
        warnings: [],
        errors: [],
        elapsedMs: 10,
        outcome: 'Usable',
      },
      warnings: [],
    },
  }));

  expect(await screen.findByText(/Model saved/)).toBeInTheDocument();
  expect(screen.getByText(/guided-model\.rvt/)).toBeInTheDocument();

  act(() => useProjectImportStore.setState({ jobId: 'unrelated-job', jobStatus: 'running', lastResult: null }));
  act(() => useProjectImportStore.setState({
    jobId: null,
    jobStatus: 'completed',
    outcomeKind: 'succeeded',
    outputFileExistsOnDisk: true,
    lastResult: {
      build: {
        succeeded: true,
        outputRvtPath: 'C:\\projects\\unrelated-model.rvt',
        passes: [],
        warnings: [],
        errors: [],
        elapsedMs: 12,
        outcome: 'Usable',
      },
      warnings: [],
    },
  }));

  expect(screen.getByText(/guided-model\.rvt/)).toBeInTheDocument();
  expect(screen.queryByText(/unrelated-model\.rvt/)).not.toBeInTheDocument();
});

it('retains accepted build completion while Simplified is unmounted', async () => {
  const intentId = 'intent-unmounted-build';
  let hostState: 'Building' | 'Completed' = 'Building';
  useGuidedSession.getState().setIntent({
    id: intentId,
    revision: 4,
    provider: { providerKind: 'PersonalDeepSeek', modelId: 'deepseek-chat' },
  });
  vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
    if (method === 'auth.status') return mockSignedOutStatus();
    return makeSnapshot(intentId, {
      state: hostState,
      reason: 'BuildAccepted',
      nextAction: hostState === 'Building' ? 'MonitorBuild' : 'None',
      acceptedBuildJobId: 'host-job-58',
      questions: [],
    });
  });

  const firstRender = renderReview(vi.fn().mockResolvedValue({ ok: true, revision: 4 }));
  await waitFor(() => expect(firstRender.client.getQueryData(['guided-questions', intentId]))
    .toMatchObject({ state: 'Building', acceptedBuildJobId: 'host-job-58' }));
  await waitFor(() => expect(useProjectImportStore.getState().jobId).toBe('host-job-58'));
  firstRender.unmount();

  act(() => useProjectImportStore.setState({
    jobId: null,
    jobStatus: 'completed',
    outcomeKind: 'succeeded',
    outputFileExistsOnDisk: null,
    lastResult: {
      build: {
        succeeded: true,
        outputRvtPath: 'C:\\projects\\unmounted-guided-model.rvt',
        passes: [],
        warnings: [],
        errors: [],
        elapsedMs: 10,
        outcome: 'Usable',
      },
      warnings: [],
    },
  }));
  hostState = 'Completed';

  const secondRender = renderReview(vi.fn().mockResolvedValue({ ok: true, revision: 4 }));
  await waitFor(() => expect(secondRender.client.getQueryData(['guided-questions', intentId]))
    .toMatchObject({ state: 'Completed', acceptedBuildJobId: 'host-job-58' }));

  expect(await screen.findByText(/Model saved/)).toBeInTheDocument();
  expect(screen.getByText(/unmounted-guided-model\.rvt/)).toBeInTheDocument();
});
