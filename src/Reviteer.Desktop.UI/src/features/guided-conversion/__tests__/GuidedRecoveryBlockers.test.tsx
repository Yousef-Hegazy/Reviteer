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
import type {
  GuidedIntentSnapshot, GuidedRecoveryAction, GuidedRecoveryBlockerKind,
} from '@/shared/contracts/generated';
import { makeSnapshot } from './guidedTestFixtures';

vi.mock('@/features/guided-conversion/components/GuidedProviderFields', () => ({
  GuidedProviderFields: ({ onSelection }: { onSelection: (provider: GuidedProvider) => void }) => {
    useEffect(() => {
      onSelection({ providerKind: 'ManagedDeepSeek', modelId: 'deepseek-chat' });
    }, [onSelection]);
    return null;
  },
}));

const intentId = 'intent-recovery-blockers';

function renderReview(prepare = vi.fn().mockResolvedValue({ ok: true, revision: 4 })) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <GuidedReview t={i18n.getFixedT('en')} language="en" connected ready
        revision={4} canPrepare preparing={false} hasDrawing
        prepare={prepare} />
    </QueryClientProvider>,
  );
}

function recoverySnapshot(
  kind: GuidedRecoveryBlockerKind,
  nextAction: GuidedRecoveryAction,
  overrides: Partial<GuidedIntentSnapshot> = {},
) {
  return makeSnapshot(intentId, {
    state: 'SimplifiedRecovery',
    reason: 'MappingReviewRequired',
    nextAction: 'ResolveLocalBlocker',
    simplifiedRecovery: {
      questionLimitReached: false,
      fullBuildRequired: true,
      buildScope: 'FullBuildRequired',
      firstBlocker: {
        kind, cadLayerName: 'A-WALL-INTR', sourceElementIds: ['A-WALL-INTR'],
        suggestedCategory: 'Walls', verificationTask: null, nextAction,
      },
      partialExportProposal: null,
    },
    ...overrides,
  });
}

function mockHost(snapshot: GuidedIntentSnapshot) {
  return vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
    if (method === 'auth.status') {
      return { signedIn: true, entitled: true, remainingJobs: 2, deviceHashPrefix: 'a1b2c3d4e5f6' };
    }
    return snapshot;
  });
}

beforeEach(async () => {
  await i18n.changeLanguage('en');
  useGuidedSession.getState().setIntent({
    id: intentId, revision: 4, provider: { providerKind: 'PersonalDeepSeek', modelId: 'deepseek-chat' },
  });
  useAccountSheetStore.getState().setOpen(false);
  useAccountSheetStore.getState().clearResumeSend();
});
afterEach(() => {
  vi.restoreAllMocks();
  useGuidedSession.getState().setIntent(null);
});

const cases: [GuidedRecoveryBlockerKind, GuidedRecoveryAction, RegExp, string][] = [
  ['NoBuildableGeometry', 'RecheckDrawing', /Nothing in this drawing can be built/, 'Recheck drawing'],
  ['MissingMapping', 'ConfirmMapping', /A-WALL-INTR is not mapped.*Walls/, 'Let the AI propose a mapping'],
  ['MissingEvidence', 'ProvideVerifiedInformation', /More verified information is needed about A-WALL-INTR/, 'Let the AI propose it'],
  ['VerificationPending', 'ProvideVerifiedInformation', /check on A-WALL-INTR is still pending/, 'Let the AI propose it'],
  ['MappingReview', 'ConfirmMapping', /mapping for A-WALL-INTR needs your review/, 'Let the AI propose a mapping'],
  ['ExcludedContent', 'ConfirmMapping', /content on A-WALL-INTR is excluded/, 'Let the AI propose a mapping'],
  ['BuildPlanUnavailable', 'RecheckDrawing', /validated build plan is unavailable/, 'Recheck drawing'],
  ['PreviewChanged', 'RecheckDrawing', /drawing changed since the review started/, 'Recheck drawing'],
];

it.each(cases)('renders a recovery card with an action for the %s blocker', async (kind, action, text, label) => {
  mockHost(recoverySnapshot(kind, action));
  renderReview();

  expect(await screen.findByTestId('guided-recovery-card')).toHaveTextContent(text);
  expect(screen.getByRole('button', { name: label })).toBeEnabled();
});

it('recovery action for a mapping blocker asks the AI to propose in chat and never hands off', async () => {
  const invoke = mockHost(recoverySnapshot('MissingMapping', 'ConfirmMapping'));
  renderReview();

  fireEvent.click(await screen.findByRole('button', { name: 'Let the AI propose a mapping' }));

  await waitFor(() => expect(invoke).toHaveBeenCalledWith(
    'ai.guidedQuestions',
    expect.objectContaining({ operation: 'run', intentId, note: expect.stringContaining('A-WALL-INTR') }), expect.anything()));
  expect(invoke).not.toHaveBeenCalledWith('ai.guidedQuestions', expect.objectContaining({ operation: 'handoff' }), expect.anything());
});

it('recheck action asks the host to revalidate the preview and overrides', async () => {
  const invoke = mockHost(recoverySnapshot('PreviewChanged', 'RecheckDrawing'));
  renderReview();

  fireEvent.click(await screen.findByRole('button', { name: 'Recheck drawing' }));

  await waitFor(() => expect(invoke).toHaveBeenCalledWith(
    'ai.guidedQuestions', expect.objectContaining({ operation: 'revalidate', intentId, operationId: expect.any(String) }), 120_000));
});

it('keeps a labelled fallback visible when SimplifiedRecovery has no blocker detail', async () => {
  mockHost(recoverySnapshot('MissingMapping', 'ConfirmMapping', {
    simplifiedRecovery: {
      questionLimitReached: true, fullBuildRequired: true, buildScope: 'FullBuildRequired',
      firstBlocker: null, partialExportProposal: null,
    },
  }));
  renderReview();

  expect(await screen.findByTestId('guided-recovery-card')).toHaveTextContent(/question limit/);
  expect(screen.getByRole('button', { name: 'Let the AI propose a mapping' })).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: /Advanced/ })).not.toBeInTheDocument();
});

it('shows the bounded host error detail only behind the Details control', async () => {
  mockHost(makeSnapshot(intentId, {
    state: 'Failed', reason: 'InvalidProviderResponse', nextAction: 'Retry',
    errorCode: 'MalformedResponse', errorDetail: 'Provider returned invalid conversion questions (evidence).',
  }));
  renderReview();

  fireEvent.click(await screen.findByRole('button', { name: 'Details' }));
  expect(await screen.findByText(/invalid conversion questions \(evidence\)/)).toBeVisible();
});

it('surfaces a rejected prepare step instead of silently doing nothing', async () => {
  useGuidedSession.getState().setIntent(null);
  mockHost(makeSnapshot('rejected-prepare', {
    state: 'Failed', reason: 'ProviderFailure', nextAction: 'Retry', current: false,
    errorCode: 'ManagedAuthRequired',
  }));
  renderReview();

  await waitFor(() => expect(screen.getByRole('button', { name: 'Send' })).toBeEnabled());
  fireEvent.click(screen.getByRole('button', { name: 'Send' }));

  expect(await screen.findByRole('alert')).toHaveTextContent(/Managed AI session has expired/);
  expect(screen.queryByRole('button', { name: /Advanced/ })).not.toBeInTheDocument();
});

function partialSnapshot() {
  return recoverySnapshot('ExcludedContent', 'ConfirmMapping', {
    nextAction: 'ReviewPartialExport',
    simplifiedRecovery: {
      questionLimitReached: false, fullBuildRequired: false, buildScope: 'PartialExportProposed',
      firstBlocker: null,
      partialExportProposal: {
        previewRevision: 4, buildableGeometryCount: 12, builtCategories: ['Walls'], excludedElementCount: 3,
        excludedCadLayerNames: ['A-ANNO'], hasPartialContent: true, requiresExplicitApproval: true, approved: false,
      },
    },
  });
}

it('offers Build what is ready as the primary action and no Advanced link', async () => {
  mockHost(partialSnapshot());
  renderReview();
  expect(await screen.findByRole('button', { name: 'Build what is ready' })).toHaveAttribute('data-variant', 'default');
  expect(screen.queryByRole('button', { name: /Advanced/ })).not.toBeInTheDocument();
});

it('final partial card says the model is ready and offers no AI re-run', async () => {
  mockHost(partialSnapshot());
  renderReview();
  expect(await screen.findByRole('button', { name: 'Build what is ready' })).toBeInTheDocument();
  expect(screen.getByText(/Everything the AI could map is ready/)).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'Let the AI propose a mapping' })).toBeNull();
});

it('records partial-export consent, rechecks the review and never opens the Advanced drawer', async () => {
  const base = partialSnapshot();
  const invoke = vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method, payload) => {
    if (method === 'auth.status') return { signedIn: true, entitled: true, remainingJobs: 2, deviceHashPrefix: 'a1b2c3d4e5f6' };
    if (method === 'conversion.build.review') return { revision: 4, fingerprint: 'fp', hasPartialContent: true, outputExists: false };
    if (method === 'conversion.build.approve' || method === 'conversion.build.partialExportConsent') return {};
    if (method === 'conversion.resolveFreeOutput') return { outputPath: (payload as { outputPath: string }).outputPath, renamed: false };
    return base;
  });
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(<QueryClientProvider client={client}><GuidedReview t={i18n.getFixedT('en')} language="en" connected ready
    revision={4} canPrepare preparing={false} hasDrawing prepare={vi.fn()} /></QueryClientProvider>);
  fireEvent.click(await screen.findByRole('button', { name: 'Build what is ready' }));
  await waitFor(() => expect(invoke).toHaveBeenCalledWith(
    'ai.guidedQuestions', expect.objectContaining({ operation: 'revalidate' }), expect.anything()));
  const methods = invoke.mock.calls.map((c) => c[0]);
  expect(methods).toEqual(expect.arrayContaining(['conversion.build.review', 'conversion.build.approve', 'conversion.build.partialExportConsent']));
  expect(invoke).toHaveBeenCalledWith('conversion.build.partialExportConsent', expect.objectContaining({ intentId, allowPartialExport: true, expectedFingerprint: 'fp' }));
  expect(screen.queryByRole('button', { name: /Advanced/ })).not.toBeInTheDocument();
});
