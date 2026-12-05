import '@/shared/i18n/i18n';
import i18n from '@/shared/i18n/i18n';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { useEffect } from 'react';
import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import { useAccountSheetStore } from '@/features/account/api/useAccountSession';
import { useGuidedSession, type GuidedProvider } from '@/features/guided-conversion/api/useGuidedQuestions';
import { GuidedReview } from '@/features/guided-conversion/components/GuidedReview';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import { photinoBridge } from '@/shared/bridge/photinoBridge';

vi.mock('@/features/guided-conversion/components/GuidedProviderFields', () => ({
  GuidedProviderFields: ({ onSelection }: { onSelection: (provider: GuidedProvider) => void }) => {
    useEffect(() => {
      onSelection({ providerKind: 'ManagedDeepSeek', modelId: 'deepseek-chat' });
    }, [onSelection]);
    return null;
  },
}));

const budget = { estimatedMicroUsd: 1500, remainingJobs: 2 };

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

beforeEach(() => {
  useGuidedSession.getState().setIntent(null);
  useAccountSheetStore.getState().setOpen(false);
  useAccountSheetStore.getState().clearResumeSend();
});
afterEach(() => vi.restoreAllMocks());

it('chains prepare and run in one step after Allow AI review when signed in', async () => {
  const prepare = vi.fn().mockResolvedValue({ ok: true, revision: 4 });
  const invoke = vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method, payload) => {
    if (method === 'auth.status') {
      return { signedIn: true, entitled: true, remainingJobs: 2, deviceHashPrefix: 'a1b2c3d4e5f6' };
    }
    const op = (payload as { operation?: string } | undefined)?.operation;
    if (op === 'snapshot') return { current: true, questions: [], answers: {} };
    if (op === 'prepare') return { ok: true, budget };
    if (op === 'run') return { ok: true, complete: false, advanced: false };
    return { ok: true };
  });
  renderReview(true, prepare);

  await waitFor(() => expect(invoke).toHaveBeenCalledWith('auth.status'));
  fireEvent.change(screen.getByRole('textbox'), { target: { value: 'Use the ground floor.' } });
  fireEvent.click(screen.getByRole('button', { name: 'Send' }));
  expect(screen.getByRole('dialog')).toBeInTheDocument();
  expect(invoke).not.toHaveBeenCalledWith('ai.guidedQuestions', expect.anything(), 120_000);
  fireEvent.click(screen.getByRole('button', { name: 'Allow AI review' }));

  await waitFor(() => {
    expect(invoke).toHaveBeenCalledWith('ai.guidedQuestions',
      expect.objectContaining({ operation: 'prepare', sharingApproved: true }), 120_000);
    expect(invoke).toHaveBeenCalledWith('ai.guidedQuestions',
      expect.objectContaining({ operation: 'run', locale: 'en', note: 'Use the ground floor.' }), 600_000);
  });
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
  const prepare = vi.fn().mockResolvedValue({ ok: true, revision: 4 });
  const invoke = vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method, payload) => {
    if (method === 'auth.status') {
      return { signedIn: true, entitled: true, remainingJobs: 0, deviceHashPrefix: 'a1b2c3d4e5f6' };
    }
    const op = (payload as { operation?: string } | undefined)?.operation;
    if (op === 'prepare') return { ok: false, reason: 'budget', budget: { reason: 'entitlement_required' } };
    return { ok: true };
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

it('surfaces the backend inference error message when run fails', async () => {
  const prepare = vi.fn().mockResolvedValue({ ok: true, revision: 4 });
  vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method, payload) => {
    if (method === 'auth.status') {
      return { signedIn: true, entitled: true, remainingJobs: 2, deviceHashPrefix: 'a1b2c3d4e5f6' };
    }
    const op = (payload as { operation?: string } | undefined)?.operation;
    if (op === 'prepare') return { ok: true, budget };
    if (op === 'run') return { ok: false, reason: 'inference', message: 'Provider returned invalid conversion questions.' };
    return { ok: true };
  });
  renderReview(true, prepare);

  await waitFor(() => {
    fireEvent.click(screen.getByRole('button', { name: 'Send' }));
    expect(screen.getByRole('dialog')).toBeInTheDocument();
  });
  fireEvent.click(screen.getByRole('button', { name: 'Allow AI review' }));

  const alert = await screen.findByRole('alert');
  expect(alert).toHaveTextContent('Provider returned invalid conversion questions.');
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

it('makes a complete streamed question actionable before the turn ends', async () => {
  let resolveRun: ((value: unknown) => void) | undefined;
  let listener: ((envelope: { id: string; ok: boolean; payloadJson?: string }) => void) | undefined;
  vi.spyOn(photinoBridge, 'subscribe').mockImplementation((cb) => {
    listener = cb;
    return () => {};
  });
  const invoke = vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (_method, payload) => {
    const op = (payload as { operation?: string }).operation;
    if (op === 'snapshot') return { current: true, questions: [], answers: {} };
    if (op === 'run') return await new Promise((resolve) => { resolveRun = resolve; });
    if (op === 'answer') return { ok: true };
    return { ok: true };
  });

  useGuidedSession.getState().setIntent({
    id: 'intent-stream-1',
    revision: 4,
    provider: { providerKind: 'PersonalDeepSeek', modelId: 'deepseek-chat' },
  });

  renderReview(true, vi.fn().mockResolvedValue({ ok: true, revision: 4 }), true);
  await waitFor(() => expect(screen.getByRole('button', { name: 'Send' })).toBeEnabled());
  fireEvent.click(screen.getByRole('button', { name: 'Send' }));
  await waitFor(() => expect(resolveRun).toBeDefined());

  const question = {
    version: 1,
    id: 'q-stream-1',
    order: 1,
    dependencyIds: [],
    prompt: 'Confirm wall height for A-WALL?',
    options: [
      { id: 'verify', label: 'Use 3200 mm' },
      { id: 'defer', label: 'Defer to Advanced' },
    ],
    recommendedOptionId: 'verify',
    rationale: 'Matches level 1 height.',
    evidenceIds: ['A-WALL'],
    uncertainty: null,
  };

  listener?.({
    id: 'progress-1',
    ok: true,
    payloadJson: JSON.stringify({
      method: 'ai.guidedQuestions',
      intentId: 'intent-stream-1',
      snapshot: { current: true, questions: [question], answers: {} },
    }),
  });

  expect(await screen.findByText('Confirm wall height for A-WALL?')).toBeInTheDocument();
  expect(screen.getByText('Checking conversion decisions…')).toBeInTheDocument();

  fireEvent.click(screen.getByRole('radio', { name: /Use 3200 mm/ }));
  fireEvent.click(screen.getByRole('button', { name: 'Submit answer' }));

  await waitFor(() =>
    expect(invoke).toHaveBeenCalledWith(
      'ai.guidedQuestions',
      expect.objectContaining({ operation: 'answer', questionId: 'q-stream-1', optionId: 'verify' }),
      120_000,
    ),
  );

  resolveRun?.({ ok: true, complete: true });
});

it('labels ManagedDeepSeek batch delivery as app-managed and caps at 5 unique cards', async () => {
  const questions = [1, 2, 3, 4, 5].map((order) => ({
    version: 1,
    id: `q-batch-${order}`,
    order,
    dependencyIds: [],
    prompt: `Question ${order}`,
    options: [
      { id: 'verify', label: 'Verify' },
      { id: 'defer', label: 'Defer' },
    ],
    recommendedOptionId: 'verify',
    rationale: 'Matches profile.',
    evidenceIds: ['A-WALL'],
    uncertainty: null,
  }));

  vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (_method, payload) => {
    const op = (payload as { operation?: string }).operation;
    if (op === 'snapshot') return { current: true, questions, answers: { 'q-batch-1': 'verify' } };
    return { ok: true };
  });

  useGuidedSession.getState().setIntent({
    id: 'intent-batch-1',
    revision: 4,
    provider: { providerKind: 'ManagedDeepSeek', modelId: 'deepseek-chat' },
    budget,
  });

  renderReview(true, vi.fn().mockResolvedValue({ ok: true, revision: 4 }));
  expect(await screen.findByText('Questions queued by Reviteer')).toBeInTheDocument();
  expect(screen.getAllByRole('heading', { level: 3 })).toHaveLength(5);
});

it('preserves pending selection, IDs, and source text when switching chat language to Arabic', async () => {
  const question = {
    version: 1,
    id: 'q-lang-1',
    order: 1,
    dependencyIds: [],
    prompt: 'Confirm Door_Family-01 width (900 mm)?',
    options: [
      { id: 'verify', label: '900 mm' },
      { id: 'defer', label: 'Defer' },
    ],
    recommendedOptionId: 'verify',
    rationale: 'Matches schedule.',
    evidenceIds: ['Door_Family-01'],
    uncertainty: null,
  };

  vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (_method, payload) => {
    const op = (payload as { operation?: string }).operation;
    if (op === 'snapshot') return { current: true, questions: [question], answers: {} };
    return { ok: true };
  });

  useGuidedSession.getState().setIntent({
    id: 'intent-lang-1',
    revision: 4,
    provider: { providerKind: 'ManagedDeepSeek', modelId: 'deepseek-chat' },
    budget,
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
  const question = {
    version: 1,
    id: 'q-a11y-1',
    order: 1,
    dependencyIds: [],
    prompt: 'Verify A-WALL thickness 200 mm',
    options: [
      { id: 'verify', label: 'Use 200 mm' },
      { id: 'defer', label: 'Defer' },
    ],
    recommendedOptionId: 'verify',
    rationale: 'Matches SBC-1101 wall profile.',
    evidenceIds: ['A-WALL'],
    uncertainty: 'Layer thickness ambiguous',
  };

  vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (_method, payload) => {
    const op = (payload as { operation?: string }).operation;
    if (op === 'snapshot') return { current: true, questions: [question], answers: {} };
    return { ok: true };
  });

  useGuidedSession.getState().setIntent({
    id: 'intent-a11y-1',
    revision: 4,
    provider: { providerKind: 'ManagedDeepSeek', modelId: 'deepseek-chat' },
    budget,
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

it('shows a clear completion banner when AI review finishes with no follow-up questions', async () => {
  useGuidedSession.getState().setIntent({
    id: 'intent-done-1',
    revision: 4,
    provider: { providerKind: 'ManagedDeepSeek', modelId: 'deepseek-chat' },
    complete: true,
  });
  vi.spyOn(photinoBridge, 'invoke').mockResolvedValue({ current: true, questions: [], answers: {} });
  renderReview(true, vi.fn().mockResolvedValue({ ok: true, revision: 4 }), true);

  expect(await screen.findByText(/AI review complete/i)).toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Review conversion' })).toBeEnabled();
});

it('auto-tracks AI-started Revit build when run returns buildJobId', async () => {
  useProjectImportStore.setState({ jobId: null, jobStatus: 'idle' });
  const invoke = vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method, payload) => {
    if (method === 'auth.status') {
      return { signedIn: true, entitled: true, remainingJobs: 2, deviceHashPrefix: 'a1b2c3d4e5f6' };
    }
    const { operation } = (payload as { operation?: string } | undefined) ?? {};
    if (operation === 'prepare') return { ok: true, budget: { estimatedMicroUsd: 100, remainingJobs: 9 } };
    if (operation === 'run') return { ok: true, complete: true, buildJobId: 'job-ai-123' };
    return { current: true, questions: [], answers: {} };
  });

  renderReview(true, vi.fn().mockResolvedValue({ ok: true, revision: 5 }), true);
  await waitFor(() => expect(invoke).toHaveBeenCalledWith('auth.status'));
  fireEvent.change(screen.getByRole('textbox'), { target: { value: 'Build it now.' } });
  fireEvent.click(screen.getByRole('button', { name: 'Send' }));
  fireEvent.click(screen.getByRole('button', { name: 'Allow AI review' }));

  await waitFor(() => {
    expect(useProjectImportStore.getState().jobId).toBe('job-ai-123');
    expect(useProjectImportStore.getState().jobStatus).toBe('running');
  });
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

  useAccountSheetStore.getState().openFromSend();
  useAccountSheetStore.getState().finishFromSend();

  expect(await screen.findByRole('dialog')).toBeInTheDocument();
  expect(useAccountSheetStore.getState().resumeSend).toBe(false);
});

it('renders the recommended option first regardless of API option order', async () => {
  useGuidedSession.getState().setIntent({
    id: 'intent-order-1',
    revision: 4,
    provider: { providerKind: 'ManagedDeepSeek', modelId: 'deepseek-chat' },
  });
  vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
    if (method === 'auth.status') {
      return { signedIn: true, entitled: true, remainingJobs: 2, deviceHashPrefix: 'a1b2c3d4e5f6' };
    }
    return {
      current: true,
      answers: {},
      questions: [{
        version: 1,
        id: 'q-order',
        order: 1,
        dependencyIds: [],
        prompt: 'Pick mapping?',
        options: [
          { id: 'opt-alt', label: 'Map to generic' },
          { id: 'verify', label: 'Verify geometry first' },
          { id: 'defer', label: 'Defer' },
        ],
        recommendedOptionId: 'verify',
        rationale: 'Needs geometry check.',
        evidenceIds: ['preflight-1'],
        uncertainty: null,
      }],
    };
  });

  renderReview(true, vi.fn().mockResolvedValue({ ok: true, revision: 4 }), true);

  const radios = await screen.findAllByRole('radio');
  expect(radios[0]).toHaveAttribute('value', 'verify');
  expect(radios[1]).toHaveAttribute('value', 'opt-alt');
  expect(radios[2]).toHaveAttribute('value', 'defer');
});
