import '@/shared/i18n/i18n';
import i18n from '@/shared/i18n/i18n';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { useEffect } from 'react';
import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import { useGuidedSession, type GuidedProvider } from '@/features/guided-conversion/api/useGuidedQuestions';
import { GuidedConversionPanel } from '@/features/guided-conversion/components/GuidedConversionPanel';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import { photinoBridge } from '@/shared/bridge/photinoBridge';
import { makeSnapshot } from './guidedTestFixtures';

vi.mock('@/features/guided-conversion/components/GuidedProviderFields', () => ({
  GuidedProviderFields: ({ onSelection }: { onSelection: (provider: GuidedProvider) => void }) => {
    useEffect(() => {
      onSelection({ providerKind: 'PersonalDeepSeek', modelId: 'deepseek-chat' });
    }, [onSelection]);
    return null;
  },
}));
vi.mock('@/features/guided-conversion/components/GuidedTemplateField', () => ({ GuidedTemplateField: () => null }));
vi.mock('@/features/project-import/components/CadIntakeSection', () => ({ CadIntakeSection: () => null }));
vi.mock('@/features/project-import/components/FirmProfileSection', () => ({ FirmProfileSection: () => null }));
vi.mock('@/features/project-import/components/ProfileRulesSheet', () => ({ ProfileRulesSheet: () => null }));
vi.mock('@/features/project-import/components/CadFileCoordinationSheet', () => ({ CadFileCoordinationSheet: () => null }));
vi.mock('@/features/project-import/components/CoordinationDecisionCard', () => ({ CoordinationDecisionCard: () => null }));
vi.mock('@/features/project-import/components/BuildProgressSection', () => ({ BuildProgressSection: () => null }));
vi.mock('@/features/health-shell/api/useRevitStatus', () => ({
  useRevitStatus: () => ({ data: { connected: true }, isError: false }),
  useLaunchRevitMutation: () => ({ isSuccess: false, reset: vi.fn(), mutate: vi.fn(), isPending: false }),
}));
vi.mock('@/features/project-import/api/useConversionPipeline', () => ({
  useCadCoordinationQuery: () => ({ data: undefined }),
  useBrowseCadMutation: () => ({ isPending: false, mutateAsync: vi.fn() }),
  useBrowseOutputMutation: () => ({ isPending: false, mutate: vi.fn() }),
  useCurrentConversionRequest: () => ({ request: { stub: true }, inputKey: 'input-key' }),
  useValidateConversionMutation: () => ({ isPending: false, mutateAsync: vi.fn() }),
}));

beforeEach(async () => {
  await i18n.changeLanguage('en');
  useGuidedSession.getState().setIntent(null);
  // validationRevision (UI counter) deliberately differs from the host preview revision.
  useProjectImportStore.setState({
    files: [{ id: 'f1', path: 'C:/a.dwg', name: 'a.dwg' }] as never,
    jobStatus: 'idle', jobId: null, validatedInputKey: 'input-key',
    validationRevision: 9, hostPreviewRevision: 4, importRevision: 1,
  });
});
afterEach(() => vi.restoreAllMocks());

function renderPanel() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(<QueryClientProvider client={client}><GuidedConversionPanel /></QueryClientProvider>);
}

it('keeps a prepared review current when validation and host preview revisions differ', async () => {
  let intentId = '';
  vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method, payload) => {
    if (method === 'auth.status') return { signedIn: true, entitled: true, remainingJobs: 2, deviceHashPrefix: 'a1b2c3d4e5f6' };
    const p = payload as { intentId?: string } | undefined;
    intentId = p?.intentId ?? intentId;
    return makeSnapshot(intentId, { previewRevision: 4, state: 'Preparing', reason: 'None', nextAction: 'ContinueCheck' });
  });
  renderPanel();
  await waitFor(() => expect(screen.getByRole('button', { name: 'Send' })).toBeEnabled());
  fireEvent.click(screen.getByRole('button', { name: 'Send' }));


  await waitFor(() => expect(useGuidedSession.getState().intent?.revision).toBe(4));
  expect(screen.queryByText(/Conversion inputs changed/)).not.toBeInTheDocument();
});

it('resets the guided session when the drawings change', async () => {
  useGuidedSession.getState().setIntent({
    id: 'intent-x', revision: 4, provider: { providerKind: 'PersonalDeepSeek', modelId: 'deepseek-chat' },
  });
  vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
    if (method === 'auth.status') return { signedIn: false, entitled: false, deviceHashPrefix: 'a1b2c3d4e5f6' };
    return makeSnapshot('intent-x', { previewRevision: 4 });
  });
  renderPanel();
  useProjectImportStore.setState({ importRevision: 2, hostPreviewRevision: null, validationRevision: 10 });
  await waitFor(() => expect(useGuidedSession.getState().intent).toBeNull());
});
