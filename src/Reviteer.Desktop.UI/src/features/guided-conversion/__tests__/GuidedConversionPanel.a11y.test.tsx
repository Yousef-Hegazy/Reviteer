import '@/shared/i18n/i18n';
import i18n from '@/shared/i18n/i18n';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { useGuidedSession } from '@/features/guided-conversion/api/useGuidedQuestions';
import { GuidedConversionPanel } from '@/features/guided-conversion/components/GuidedConversionPanel';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import { photinoBridge } from '@/shared/bridge/photinoBridge';
import { useShellStore } from '@/shared/stores/useShellStore';
import { expectNamedControls } from '@/shared/testing/accessibleNames';
import { makeSnapshot } from './guidedTestFixtures';

vi.mock('@/features/guided-conversion/components/GuidedProviderFields', () => ({ GuidedProviderFields: () => null }));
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

beforeEach(() => {
  useGuidedSession.getState().setIntent(null);
  useProjectImportStore.setState({
    files: [{ id: 'f1', path: 'C:/a.dwg', name: 'a.dwg' }] as never,
    jobStatus: 'idle', jobId: null, validatedInputKey: 'input-key',
    validationRevision: 1, hostPreviewRevision: 1, importRevision: 1,
  });
  vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method, payload) => {
    if (method === 'auth.status') return { signedIn: false, entitled: false, deviceHashPrefix: 'a1b2c3d4e5f6' };
    const intentId = (payload as { intentId?: string } | undefined)?.intentId ?? 'intent-a11y';
    return makeSnapshot(intentId, { previewRevision: 1 });
  });
});
afterEach(() => vi.restoreAllMocks());

describe.each([
  { locale: 'en', dir: 'ltr' },
  { locale: 'ar', dir: 'rtl' },
] as const)('GuidedConversionPanel accessibility smoke ($locale)', ({ locale, dir }) => {
  beforeEach(async () => {
    useShellStore.getState().setLocale(locale);
    await i18n.changeLanguage(locale);
  });
  afterEach(async () => {
    useShellStore.getState().setLocale('en');
    await i18n.changeLanguage('en');
  });

  it('exposes a named landmark with matching language and direction', async () => {
    render(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <GuidedConversionPanel />
    </QueryClientProvider>);

    const panel = screen.getByRole('complementary', { name: i18n.getFixedT(locale)('guided.prepare') });
    expect(panel).toHaveAttribute('lang', locale);
    expect(panel).toHaveAttribute('dir', dir);
    await waitFor(() => expect(screen.getAllByRole('button').length).toBeGreaterThan(0));
  });

  it('gives every visible control an accessible name', async () => {
    render(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <GuidedConversionPanel />
    </QueryClientProvider>);

    await waitFor(() => expect(screen.getAllByRole('button').length).toBeGreaterThan(0));
    expectNamedControls();
  });
});
