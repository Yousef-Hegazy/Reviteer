import '@/shared/i18n/i18n';
import i18n from '@/shared/i18n/i18n';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { useEffect } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { useGuidedSession, type GuidedProvider } from '@/features/guided-conversion/api/useGuidedQuestions';
import { GuidedReview } from '@/features/guided-conversion/components/GuidedReview';
import {
  deriveGuidedStage, getSendBlocker, type GuidedStageInputs,
} from '@/features/guided-conversion/hooks/useGuidedStage';
import { providerConsentKey, useConversionMode } from '@/features/guided-conversion/store/useConversionMode';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import { photinoBridge } from '@/shared/bridge/photinoBridge';
import { makeSnapshot } from './guidedTestFixtures';

const PERSONAL: GuidedProvider = { providerKind: 'PersonalDeepSeek', modelId: 'deepseek-chat' };

vi.mock('@/features/guided-conversion/components/GuidedProviderFields', () => ({
  GuidedProviderFields: ({ onSelection }: { onSelection: (provider: GuidedProvider) => void }) => {
    useEffect(() => {
      onSelection({ providerKind: 'PersonalDeepSeek', modelId: 'deepseek-chat' });
    }, [onSelection]);
    return <span>AI chip</span>;
  },
}));

function stageInput(overrides: Partial<GuidedStageInputs> = {}): GuidedStageInputs {
  return {
    intent: null, snapshot: undefined, revision: 4, answerPending: false, busy: false, connected: true,
    ready: true, runNeedsRefresh: false, isFetching: false, hasMutationError: false, jobId: null,
    jobStatus: 'idle', trackedBuildJobId: null, completedBuildEvidence: null, ...overrides,
  };
}

describe('getSendBlocker', () => {
  const base = {
    hasDrawing: true, connected: true, ready: true, hasProvider: true, canPrepare: true, managedSignedOut: false,
  };
  it('names exactly one blocker in the order the user must fix them', () => {
    expect(getSendBlocker({ ...base, hasDrawing: false, canPrepare: false })).toBe('addDrawing');
    expect(getSendBlocker({ ...base, canPrepare: false })).toBe('selectProfile');
    expect(getSendBlocker({ ...base, connected: false })).toBe('openRevit');
    expect(getSendBlocker({ ...base, connected: false, ready: false })).toBeNull();
    expect(getSendBlocker({ ...base, hasProvider: false })).toBe('chooseAi');
    expect(getSendBlocker({ ...base, managedSignedOut: true })).toBe('signIn');
    expect(getSendBlocker(base)).toBeNull();
  });
});

describe('deriveGuidedStage', () => {
  const intent = { id: 'i1', revision: 4, provider: { providerKind: 'PersonalDeepSeek' } };
  it('resolves one stage per situation', () => {
    expect(deriveGuidedStage(stageInput()).stage).toBe('compose');
    expect(deriveGuidedStage(stageInput({ intent })).stage).toBe('loading');
    expect(deriveGuidedStage(stageInput({ intent, snapshot: makeSnapshot('i1', { state: 'Checking' }) })).stage)
      .toBe('working');
    expect(deriveGuidedStage(stageInput({ intent, snapshot: makeSnapshot('i1', { state: 'Failed' }) })).stage)
      .toBe('recovery');
  });
  it('treats a review for another preview revision as stale', () => {
    const snapshot = makeSnapshot('i1', { previewRevision: 3 });
    expect(deriveGuidedStage(stageInput({ intent, snapshot })).stage).toBe('stale');
  });
});

function renderReview(props: Partial<Parameters<typeof GuidedReview>[0]> = {}) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const prepare = vi.fn().mockResolvedValue({ ok: true, revision: 4 });
  render(
    <QueryClientProvider client={client}>
      <GuidedReview t={i18n.getFixedT('en')} language="en" connected ready revision={4} canPrepare
        preparing={false} hasDrawing prepare={prepare} onReview={vi.fn()} {...props} />
    </QueryClientProvider>,
  );
  return { prepare };
}

beforeEach(async () => {
  await i18n.changeLanguage('en');
  useGuidedSession.getState().setIntent(null);
  useConversionMode.setState({ consentedProviders: [], draftNote: '' });
  useProjectImportStore.setState({ jobId: null, jobStatus: 'idle', lastResult: null });
  vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method, payload) => {
    if (method === 'auth.status') return { signedIn: false, entitled: false, deviceHashPrefix: 'a1b2c3d4e5f6' };
    const intentId = (payload as { intentId?: string } | undefined)?.intentId ?? 'chat-intent';
    return makeSnapshot(intentId, { state: 'Preparing', reason: 'None', nextAction: 'ContinueCheck' });
  });
});
afterEach(() => vi.restoreAllMocks());

describe('guided composer', () => {
  it('explains why Send is unavailable once and offers the primary action', () => {
    const onAddDrawing = vi.fn();
    renderReview({ hasDrawing: false, canPrepare: false, onAddDrawing });
    expect(screen.getByTestId('guided-send-blocker')).toHaveTextContent('Add a drawing to start.');
    expect(screen.getByRole('button', { name: 'Send' })).toBeDisabled();
    fireEvent.click(screen.getByRole('button', { name: 'Add drawing' }));
    expect(onAddDrawing).toHaveBeenCalledTimes(1);
  });

  it('offers Open Revit when the drawing is checked but Revit is not connected', () => {
    const onOpenRevit = vi.fn();
    renderReview({ connected: false, ready: true, onOpenRevit });
    fireEvent.click(screen.getByRole('button', { name: 'Open Revit' }));
    expect(onOpenRevit).toHaveBeenCalledTimes(1);
  });

  it('shows consent inline, sends without a modal, and remembers consent for that provider', async () => {
    const { prepare } = renderReview();
    expect(screen.getByTestId('guided-consent-note')).toBeInTheDocument();
    await waitFor(() => expect(screen.getByRole('button', { name: 'Send' })).toBeEnabled());
    fireEvent.click(screen.getByRole('button', { name: 'Send' }));
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    await waitFor(() => expect(prepare).toHaveBeenCalledTimes(1));
    expect(useConversionMode.getState().consentedProviders).toContain(providerConsentKey(PERSONAL));
  });

  it('does not show the consent note again for a provider that already consented', async () => {
    useConversionMode.setState({ consentedProviders: [providerConsentKey(PERSONAL)] });
    renderReview();
    await waitFor(() => expect(screen.getByRole('button', { name: 'Send' })).toBeEnabled());
    expect(screen.queryByTestId('guided-consent-note')).not.toBeInTheDocument();
  });

  it('keeps the typed note in the store so it survives a remount', () => {
    renderReview();
    fireEvent.change(screen.getByRole('textbox'), { target: { value: 'Ground floor is level 2' } });
    expect(useConversionMode.getState().draftNote).toBe('Ground floor is level 2');
  });
});
