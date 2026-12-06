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

const admittedBudget = {
  status: 'Admitted' as const,
  estimatedMicroUsd: 1500,
  remainingJobs: 2,
  refusalCode: null,
};

function renderReview(
  connected: boolean,
  prepare: () => Promise<{ ok: true; revision: number } | { ok: false; error?: string }>,
  ready = false,
) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <GuidedReview t={i18n.getFixedT('en')} language="en" connected={connected}
        revision={4} ready={ready} canPrepare preparing={false} hasDrawing
        prepare={prepare} onReview={vi.fn()} />
    </QueryClientProvider>,
  );
}

beforeEach(async () => {
  await i18n.changeLanguage('en');
  useGuidedSession.getState().setIntent(null);
  useAccountSheetStore.getState().setOpen(false);
  useAccountSheetStore.getState().clearResumeSend();
  useProjectImportStore.setState({ jobId: null, jobStatus: 'idle', lastResult: null });
});
afterEach(() => vi.restoreAllMocks());

it('shows the managed quote after prepare and requires a separate run action', async () => {
  const intentId = 'intent-managed-review';
  const prepare = vi.fn().mockResolvedValue({ ok: true, revision: 4 });
  let latest = makeSnapshot(intentId, {
    state: 'Preparing',
    reason: 'None',
    nextAction: 'ContinueCheck',
    questions: [],
    budget: admittedBudget,
  });
  const invoke = vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method, payload) => {
    if (method === 'auth.status') {
      return { signedIn: true, entitled: true, remainingJobs: 2, deviceHashPrefix: 'a1b2c3d4e5f6' };
    }
    const op = (payload as { operation?: string } | undefined)?.operation;
    if (op === 'prepare' || op === 'snapshot') return latest;
    if (op === 'run') {
      latest = makeSnapshot(intentId, {
        sequence: 2,
        state: 'AdvancedRequired',
        reason: 'NoBuildableOutput',
        nextAction: 'ReviewInAdvanced',
        questions: [],
        budget: admittedBudget,
      });
    }
    return latest;
  });
  renderReview(true, prepare, true);

  await waitFor(() => expect(invoke).toHaveBeenCalledWith('auth.status'));
  fireEvent.change(screen.getByRole('textbox'), { target: { value: 'Use the ground floor.' } });
  fireEvent.click(screen.getByRole('button', { name: 'Send' }));
  expect(screen.getByRole('dialog')).toBeInTheDocument();
  expect(invoke).not.toHaveBeenCalledWith('ai.guidedQuestions', expect.anything(), 120_000);
  fireEvent.click(screen.getByRole('button', { name: 'Allow AI review' }));

  await waitFor(() => {
    expect(invoke).toHaveBeenCalledWith('ai.guidedQuestions',
      expect.objectContaining({ operation: 'prepare', sharingApproved: true }), 120_000);
  });
  expect(await screen.findByText('$0.0015')).toBeInTheDocument();
  expect(invoke).not.toHaveBeenCalledWith('ai.guidedQuestions', expect.objectContaining({ operation: 'run' }), 600_000);
  fireEvent.click(screen.getByRole('button', { name: 'Run AI review' }));
  await waitFor(() => expect(invoke).toHaveBeenCalledWith('ai.guidedQuestions',
    expect.objectContaining({ operation: 'run', locale: 'en', note: 'Use the ground floor.', operationId: expect.any(String) }), 600_000));
  expect(prepare).toHaveBeenCalledTimes(1);
});

it('opens AccountSheet without calling ai.guidedQuestions when ManagedDeepSeek is selected while signed out', async () => {
  const prepare = vi.fn().mockResolvedValue({ ok: true, revision: 4 });
  const invoke = vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
    if (method === 'auth.status') {
      return { signedIn: false, entitled: false, deviceHashPrefix: 'a1b2c3d4e5f6' };
    }
    return { ok: true };
  });
  renderReview(true, prepare);

  await waitFor(() => expect(screen.getByRole('button', { name: 'Send' })).toBeEnabled());
  fireEvent.click(screen.getByRole('button', { name: 'Send' }));

  expect(useAccountSheetStore.getState().open).toBe(true);
  expect(prepare).not.toHaveBeenCalled();
  expect(invoke).not.toHaveBeenCalledWith('ai.guidedQuestions', expect.anything(), 120_000);
});

it('does not call run and shows budget refusal alert when prepare returns reason budget', async () => {
  const intentId = 'intent-budget-refusal';
  const prepare = vi.fn().mockResolvedValue({ ok: true, revision: 4 });
  const invoke = vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method, payload) => {
    if (method === 'auth.status') {
      return { signedIn: true, entitled: true, remainingJobs: 0, deviceHashPrefix: 'a1b2c3d4e5f6' };
    }
    const op = (payload as { operation?: string } | undefined)?.operation;
    if (op === 'prepare' || op === 'snapshot') return makeSnapshot(intentId, {
      state: 'Preparing',
      reason: 'BudgetExhausted',
      nextAction: 'ContinueCheck',
      questions: [],
      budget: { status: 'Refused', estimatedMicroUsd: null, remainingJobs: 0, refusalCode: 'entitlement_required' },
    });
    return makeSnapshot(intentId);
  });
  renderReview(true, prepare);

  await waitFor(() => expect(invoke).toHaveBeenCalledWith('auth.status'));
  await waitFor(() => {
    fireEvent.click(screen.getByRole('button', { name: 'Send' }));
    expect(screen.getByRole('dialog')).toBeInTheDocument();
  });
  fireEvent.click(screen.getByRole('button', { name: 'Allow AI review' }));

  const alert = await screen.findByRole('alert');
  expect(alert).toHaveTextContent('Your account does not have an active Managed AI plan for this PC.');
  expect(invoke).toHaveBeenCalledWith('ai.guidedQuestions',
    expect.objectContaining({ operation: 'prepare', sharingApproved: true }), 120_000);
  expect(invoke).not.toHaveBeenCalledWith('ai.guidedQuestions',
    expect.objectContaining({ operation: 'run' }), 600_000);
});

it('shows retry and recovery when a host provider failure is retryable', async () => {
  const intentId = 'intent-provider-failure';
  const prepare = vi.fn().mockResolvedValue({ ok: true, revision: 4 });
  vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method, payload) => {
    if (method === 'auth.status') {
      return { signedIn: true, entitled: true, remainingJobs: 2, deviceHashPrefix: 'a1b2c3d4e5f6' };
    }
    const op = (payload as { operation?: string } | undefined)?.operation;
    if (op === 'prepare' || op === 'snapshot') return makeSnapshot(intentId, {
      state: 'Preparing', reason: 'None', nextAction: 'ContinueCheck', questions: [], budget: admittedBudget,
    });
    if (op === 'run') return makeSnapshot(intentId, {
      sequence: 2, state: 'Retryable', reason: 'ProviderFailure', nextAction: 'Retry',
      errorCode: 'MalformedResponse', retryable: true, questions: [], budget: admittedBudget,
    });
    return makeSnapshot(intentId);
  });
  renderReview(true, prepare, true);

  await waitFor(() => {
    fireEvent.click(screen.getByRole('button', { name: 'Send' }));
    expect(screen.getByRole('dialog')).toBeInTheDocument();
  });
  fireEvent.click(screen.getByRole('button', { name: 'Allow AI review' }));

  expect(await screen.findByText('$0.0015')).toBeInTheDocument();
  fireEvent.click(screen.getByRole('button', { name: 'Run AI review' }));
  expect(await screen.findByRole('alert')).toHaveTextContent(/AI review could not finish/i);
  expect(screen.getByRole('button', { name: 'Retry AI review' })).toBeEnabled();
});

it('uses Send for local preparation while Revit is disconnected', async () => {
  const prepare = vi.fn().mockResolvedValue({ ok: true, revision: 4 });
  const invoke = vi.spyOn(photinoBridge, 'invoke');
  renderReview(false, prepare);
  fireEvent.click(screen.getByRole('button', { name: 'Send' }));
  await waitFor(() => expect(prepare).toHaveBeenCalledTimes(1));
  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  expect(invoke).not.toHaveBeenCalledWith('ai.guidedQuestions', expect.anything(), 120_000);
});

it('shows actionable local validation errors when Send is used offline', async () => {
  const prepare = vi.fn().mockResolvedValue({ ok: false, error: 'Choose a profile and a supported output path.' });
  const invoke = vi.spyOn(photinoBridge, 'invoke');
  renderReview(false, prepare);

  fireEvent.click(screen.getByRole('button', { name: 'Send' }));

  expect(await screen.findByRole('alert')).toHaveTextContent('Choose a profile and a supported output path.');
  expect(invoke).not.toHaveBeenCalledWith('ai.guidedQuestions', expect.anything(), expect.any(Number));
});

it('makes a complete streamed question actionable before the turn ends', async () => {
  const intentId = 'intent-stream-1';
  let resolveRun: ((snapshot: ReturnType<typeof makeSnapshot>) => void) | undefined;
  let listener: Parameters<typeof photinoBridge.subscribe>[0] | undefined;
  vi.spyOn(photinoBridge, 'subscribe').mockImplementation((callback) => {
    listener = callback;
    return () => {};
  });
  const question = {
    ...makeQuestion(1),
    prompt: 'Confirm wall height for A-WALL?',
    options: [
      { id: 'verify', label: 'Use 3200 mm', action: 'Verify' as const,
        verificationTask: 'Confirm the height against the drawing.', effect: 'KeepExistingMapping' as const },
      { id: 'defer', label: 'Defer to Advanced', action: 'Defer' as const, effect: 'Unverified' as const },
    ],
  };
  const answered = makeSnapshot(intentId, {
    sequence: 3,
    state: 'Checking',
    reason: 'None',
    nextAction: 'ContinueCheck',
    questions: [makeRecord(question, 'Resolved', 'verify')],
  });
  const invoke = vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method, payload) => {
    if (method === 'auth.status') return { signedIn: false, entitled: false, deviceHashPrefix: 'a1b2c3d4e5f6' };
    const op = (payload as { operation?: string }).operation;
    if (op === 'snapshot') return makeSnapshot(intentId, {
      state: 'Preparing', reason: 'None', nextAction: 'ContinueCheck', questions: [],
    });
    if (op === 'run') return await new Promise<ReturnType<typeof makeSnapshot>>((resolve) => { resolveRun = resolve; });
    if (op === 'answer') return makeAnswerResponse(answered);
    return makeSnapshot(intentId);
  });

  useGuidedSession.getState().setIntent({
    id: intentId,
    revision: 4,
    provider: { providerKind: 'PersonalDeepSeek', modelId: 'deepseek-chat' },
  });

  renderReview(true, vi.fn().mockResolvedValue({ ok: true, revision: 4 }), true);
  fireEvent.click(await screen.findByRole('button', { name: 'Run AI review' }));
  await waitFor(() => expect(resolveRun).toBeDefined());

  act(() => listener?.({
    id: 'progress-1',
    ok: true,
    payloadJson: JSON.stringify({
      method: 'ai.guidedQuestions',
      intentId,
      snapshot: makeSnapshot(intentId, { sequence: 2, questions: [makeRecord(question)] }),
    }),
  }));

  expect(await screen.findByText('Confirm wall height for A-WALL?')).toBeInTheDocument();
  fireEvent.click(screen.getByRole('radio', { name: /Use 3200 mm/ }));
  fireEvent.click(screen.getByRole('button', { name: 'Submit answer' }));

  await waitFor(() => expect(invoke).toHaveBeenCalledWith(
    'ai.guidedQuestions',
    expect.objectContaining({ operation: 'answer', questionId: 'q-1', optionId: 'verify', operationId: expect.any(String) }),
    600_000,
  ));
  expect(await screen.findByText(/Checking the answers against the current drawing/i)).toBeInTheDocument();
  resolveRun?.(answered);
});

it('shows one active question from an app-managed batch and the batch progress', async () => {
  const intentId = 'intent-batch-1';
  const records = [1, 2, 3, 4, 5].map((order) => makeRecord(makeQuestion(order)));
  vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
    if (method === 'auth.status') return { signedIn: true, entitled: true, remainingJobs: 2, deviceHashPrefix: 'a1b2c3d4e5f6' };
    return makeSnapshot(intentId, { questions: records });
  });

  useGuidedSession.getState().setIntent({
    id: intentId,
    revision: 4,
    provider: { providerKind: 'ManagedDeepSeek', modelId: 'deepseek-chat' },
  });

  renderReview(true, vi.fn().mockResolvedValue({ ok: true, revision: 4 }), true);
  expect(await screen.findByRole('heading', { name: 'Question 1?' })).toBeInTheDocument();
  expect(screen.getAllByRole('heading', { name: /^Question \d+\?$/ })).toHaveLength(1);
  expect(screen.getByText('Question 1 of 5')).toBeInTheDocument();
});

it('preserves pending selection, IDs, and source text when switching chat language to Arabic', async () => {
  const intentId = 'intent-lang-1';
  const question = {
    ...makeQuestion(1),
    id: 'q-lang-1',
    decisionId: 'decision-q-lang-1',
    prompt: 'Confirm Door_Family-01 width (900 mm)?',
    options: [
      { id: 'verify', label: '900 mm', action: 'Verify' as const,
        verificationTask: 'Confirm the schedule.', effect: 'KeepExistingMapping' as const },
      { id: 'defer', label: 'Defer', action: 'Defer' as const, effect: 'Unverified' as const },
    ],
    rationale: 'Matches schedule.',
    evidenceIds: ['Door_Family-01'],
  };

  vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
    if (method === 'auth.status') return { signedIn: false, entitled: false, deviceHashPrefix: 'a1b2c3d4e5f6' };
    return makeSnapshot(intentId, { questions: [makeRecord(question)] });
  });

  useGuidedSession.getState().setIntent({
    id: intentId,
    revision: 4,
    provider: { providerKind: 'ManagedDeepSeek', modelId: 'deepseek-chat' },
  });

  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const { rerender } = render(
    <QueryClientProvider client={client}>
      <GuidedReview t={i18n.getFixedT('en')} language="en" connected revision={4} ready canPrepare
        preparing={false} hasDrawing prepare={vi.fn().mockResolvedValue({ ok: true, revision: 4 })} onReview={vi.fn()} />
    </QueryClientProvider>,
  );

  expect(await screen.findByText('Recommended')).toBeInTheDocument();
  const radio = screen.getByRole('radio', { name: /900 mm/ });
  fireEvent.click(radio);
  expect(useGuidedSession.getState().selections['q-lang-1']).toBe('verify');

  rerender(
    <QueryClientProvider client={client}>
      <GuidedReview t={i18n.getFixedT('ar')} language="ar" connected revision={4} ready canPrepare
        preparing={false} hasDrawing prepare={vi.fn().mockResolvedValue({ ok: true, revision: 4 })} onReview={vi.fn()} />
    </QueryClientProvider>,
  );

  expect(screen.getByText('موصى به')).toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'إرسال الإجابة' })).toBeEnabled();
  expect(screen.getByText('Door_Family-01')).toBeInTheDocument();
  expect(useGuidedSession.getState().selections['q-lang-1']).toBe('verify');
  expect(useGuidedSession.getState().intent?.id).toBe('intent-lang-1');
});

it('exposes accessible Recommended rationale, mixed-direction bdi, and explicit submit in EN LTR and AR RTL across themes', async () => {
  const intentId = 'intent-a11y-1';
  const question = {
    ...makeQuestion(1),
    id: 'q-a11y-1',
    decisionId: 'decision-q-a11y-1',
    prompt: 'Verify A-WALL thickness 200 mm',
    options: [
      { id: 'verify', label: 'Use 200 mm', action: 'Verify' as const,
        verificationTask: 'Confirm the thickness against the profile.', effect: 'KeepExistingMapping' as const },
      { id: 'defer', label: 'Defer', action: 'Defer' as const, effect: 'Unverified' as const },
    ],
    rationale: 'Matches SBC-1101 wall profile.',
    evidenceIds: ['A-WALL'],
    uncertainty: 'Layer thickness ambiguous',
  };

  vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
    if (method === 'auth.status') return { signedIn: false, entitled: false, deviceHashPrefix: 'a1b2c3d4e5f6' };
    return makeSnapshot(intentId, { questions: [makeRecord(question)] });
  });

  useGuidedSession.getState().setIntent({
    id: intentId,
    revision: 4,
    provider: { providerKind: 'ManagedDeepSeek', modelId: 'deepseek-chat' },
  });

  document.documentElement.classList.add('dark');
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const { rerender } = render(
    <div dir="ltr" lang="en">
      <QueryClientProvider client={client}>
        <GuidedReview t={i18n.getFixedT('en')} language="en" connected revision={4} ready canPrepare
          preparing={false} hasDrawing prepare={vi.fn().mockResolvedValue({ ok: true, revision: 4 })} onReview={vi.fn()} />
      </QueryClientProvider>
    </div>,
  );

  const radioGroup = await screen.findByRole('radiogroup', { name: /Verify A-WALL thickness 200 mm/ });
  expect(radioGroup).toBeInTheDocument();
  const recommendedRadio = screen.getByRole('radio', { name: /Use 200 mm/ });
  const describedById = recommendedRadio.getAttribute('aria-describedby');
  expect(describedById).toBeTruthy();
  expect(document.getElementById(describedById!)).toHaveTextContent('Matches SBC-1101 wall profile.');
  expect(screen.getByText('A-WALL').tagName.toLowerCase()).toBe('bdi');
  expect(screen.getByRole('button', { name: 'Submit answer' })).toBeDisabled();

  rerender(
    <div dir="rtl" lang="ar">
      <QueryClientProvider client={client}>
        <GuidedReview t={i18n.getFixedT('ar')} language="ar" connected revision={4} ready canPrepare
          preparing={false} hasDrawing prepare={vi.fn().mockResolvedValue({ ok: true, revision: 4 })} onReview={vi.fn()} />
      </QueryClientProvider>
    </div>,
  );

  expect(screen.getByRole('button', { name: 'إرسال الإجابة' })).toBeDisabled();
  fireEvent.click(screen.getByRole('radio', { name: /Use 200 mm/ }));
  expect(screen.getByRole('button', { name: 'إرسال الإجابة' })).toBeEnabled();
  document.documentElement.classList.remove('dark');
});

it('surfaces an error alert when prepare() fails instead of failing silently', async () => {
  const prepare = vi.fn().mockResolvedValue({ ok: false, error: 'Coordination decision required before AI review.' });
  vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
    if (method === 'auth.status') {
      return { signedIn: true, entitled: true, remainingJobs: 2, deviceHashPrefix: 'a1b2c3d4e5f6' };
    }
    return { ok: true };
  });
  renderReview(true, prepare);

  await waitFor(() => {
    fireEvent.click(screen.getByRole('button', { name: 'Send' }));
    expect(screen.getByRole('dialog')).toBeInTheDocument();
  });
  fireEvent.click(screen.getByRole('button', { name: 'Allow AI review' }));

  const alert = await screen.findByRole('alert');
  expect(alert).toHaveTextContent('Coordination decision required before AI review.');
});

it('keeps Send disabled while auth.status is still loading for ManagedDeepSeek', () => {
  const prepare = vi.fn().mockResolvedValue({ ok: true, revision: 4 });
  vi.spyOn(photinoBridge, 'invoke').mockImplementation(() => new Promise(() => {}));
  renderReview(true, prepare);

  expect(screen.getByRole('button', { name: 'Send' })).toBeDisabled();
  expect(useAccountSheetStore.getState().open).toBe(false);
});

it('shows recovery instead of conversion review when a completed run has no buildable plan', async () => {
  const intentId = 'intent-done-1';
  useGuidedSession.getState().setIntent({
    id: intentId,
    revision: 4,
    provider: { providerKind: 'ManagedDeepSeek', modelId: 'deepseek-chat' },
  });
  vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
    if (method === 'auth.status') return { signedIn: true, entitled: true, remainingJobs: 2, deviceHashPrefix: 'a1b2c3d4e5f6' };
    return makeSnapshot(intentId, {
      state: 'AdvancedRequired', reason: 'NoBuildableOutput', nextAction: 'ReviewInAdvanced', questions: [],
      buildPlan: { previewRevision: 4, buildableGeometryCount: 0, excludedElementCount: 0,
        defaultedItemCount: 0, unresolvedItemCount: 0, missingCategories: [], partialExportAvailable: false,
        outputExists: false, validated: false, builtCategories: [], mappingSource: 'Unknown',
        verifiedProfileMappingCount: 0, verifiedOverrideMappingCount: 0 },
    });
  });
  renderReview(true, vi.fn().mockResolvedValue({ ok: true, revision: 4 }), true);

  expect(await screen.findByText(/No validated buildable Revit output/i)).toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Continue in Advanced' })).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'Review conversion' })).not.toBeInTheDocument();
});

it('does not start a Revit job from a provider-reported buildJobId', async () => {
  const intentId = 'intent-provider-job-id';
  const invoke = vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method, payload) => {
    if (method === 'auth.status') {
      return { signedIn: true, entitled: true, remainingJobs: 2, deviceHashPrefix: 'a1b2c3d4e5f6' };
    }
    const { operation } = (payload as { operation?: string } | undefined) ?? {};
    if (operation === 'snapshot') return makeSnapshot(intentId, {
      state: 'Preparing', reason: 'None', nextAction: 'ContinueCheck', questions: [],
    });
    if (operation === 'run') return {
      ...makeSnapshot(intentId, {
        sequence: 2, state: 'ReadyForApproval', reason: 'ReviewReady', nextAction: 'ApproveBuild',
        acceptedBuildJobId: null, questions: [],
        buildPlan: { previewRevision: 4, buildableGeometryCount: 1, excludedElementCount: 0,
          defaultedItemCount: 0, unresolvedItemCount: 0, missingCategories: [], partialExportAvailable: false,
          outputExists: false, validated: true, builtCategories: ['Walls'], mappingSource: 'ExistingProfileRules',
          verifiedProfileMappingCount: 1, verifiedOverrideMappingCount: 0 },
      }),
      buildJobId: 'provider-job-57',
    };
    return makeSnapshot(intentId);
  });
  useGuidedSession.getState().setIntent({
    id: intentId,
    revision: 4,
    provider: { providerKind: 'PersonalDeepSeek', modelId: 'deepseek-chat' },
  });

  renderReview(true, vi.fn().mockResolvedValue({ ok: true, revision: 4 }), true);
  fireEvent.click(await screen.findByRole('button', { name: 'Run AI review' }));

  await waitFor(() => expect(invoke).toHaveBeenCalledWith('ai.guidedQuestions',
    expect.objectContaining({ operation: 'run' }), 600_000));
  expect(useProjectImportStore.getState().jobId).toBeNull();
  expect(useProjectImportStore.getState().jobStatus).toBe('idle');
  expect(screen.queryByText(/Building in Revit/)).not.toBeInTheDocument();
});

it('opens permission dialog automatically when AccountSheet completes sign-in from Send', async () => {
  vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
    if (method === 'auth.status') {
      return { signedIn: true, entitled: true, remainingJobs: 2, deviceHashPrefix: 'a1b2c3d4e5f6' };
    }
    return { ok: true };
  });

  renderReview(true, vi.fn().mockResolvedValue({ ok: true, revision: 4 }));
  await waitFor(() => expect(screen.getByRole('button', { name: 'Send' })).toBeEnabled());

  act(() => {
    useAccountSheetStore.getState().openFromSend();
    useAccountSheetStore.getState().finishFromSend();
  });

  expect(await screen.findByRole('dialog')).toBeInTheDocument();
  expect(useAccountSheetStore.getState().resumeSend).toBe(false);
});

it('renders the recommended option first regardless of API option order', async () => {
  const intentId = 'intent-order-1';
  useGuidedSession.getState().setIntent({
    id: intentId,
    revision: 4,
    provider: { providerKind: 'ManagedDeepSeek', modelId: 'deepseek-chat' },
  });
  const question = {
    ...makeQuestion(1),
    id: 'q-order',
    decisionId: 'decision-q-order',
    prompt: 'Pick mapping?',
    options: [
      { id: 'opt-alt', label: 'Map to generic', action: 'Resolve' as const, effect: 'ChangeMapping' as const },
      { id: 'verify', label: 'Verify geometry first', action: 'Verify' as const,
        verificationTask: 'Inspect the geometry.', effect: 'KeepExistingMapping' as const },
      { id: 'defer', label: 'Defer', action: 'Defer' as const, effect: 'Unverified' as const },
    ],
    recommendedOptionId: 'verify',
    rationale: 'Needs geometry check.',
    evidenceIds: ['preflight-1'],
    uncertainty: null,
  };
  vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
    if (method === 'auth.status') {
      return { signedIn: true, entitled: true, remainingJobs: 2, deviceHashPrefix: 'a1b2c3d4e5f6' };
    }
    return makeSnapshot(intentId, { questions: [makeRecord(question)] });
  });

  renderReview(true, vi.fn().mockResolvedValue({ ok: true, revision: 4 }), true);

  const radios = await screen.findAllByRole('radio');
  expect(radios[0]).toHaveAttribute('value', 'verify');
  expect(radios[1]).toHaveAttribute('value', 'opt-alt');
  expect(radios[2]).toHaveAttribute('value', 'defer');
});
