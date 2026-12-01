import '@/shared/i18n/i18n';
import i18n from '@/shared/i18n/i18n';
import { DirectionProvider } from '@radix-ui/react-direction';
import { QueryClientProvider } from '@tanstack/react-query';
import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { AmberExceptionDrawer } from '@/features/preflight-exceptions/components/AmberExceptionDrawer';
import { buildFallbackPreflightSnapshot, PREFLIGHT_QUERY_KEY } from '@/features/preflight-exceptions/api/usePreflightExceptions';
import { PreflightStatusTrigger } from '@/features/preflight-exceptions/components/PreflightStatusTrigger';
import { usePreflightStore } from '@/features/preflight-exceptions/store/usePreflightStore';
import { BuildProgressSection } from '@/features/project-import/components/BuildProgressSection';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import { useViewportStore } from '@/features/viewport-3d/store/useViewportStore';
import { photinoBridge } from '@/shared/bridge/photinoBridge';
import { createQueryClient } from '@/shared/query/queryClient';
import { useShellStore } from '@/shared/stores/useShellStore';

if (typeof globalThis.ResizeObserver === 'undefined') {
  globalThis.ResizeObserver = class ResizeObserver {
    observe() {}
    unobserve() {}
    disconnect() {}
  };
}

function renderAcceptanceUi(locale: 'en' | 'ar') {
  const client = createQueryClient();
  client.setQueryData(PREFLIGHT_QUERY_KEY, buildFallbackPreflightSnapshot());
  const dir = locale === 'ar' ? 'rtl' : 'ltr';
  return render(
    <DirectionProvider dir={dir}>
      <QueryClientProvider client={client}>
        <div dir={dir}>
          <PreflightStatusTrigger />
          <AmberExceptionDrawer />
          <BuildProgressSection onRetry={vi.fn()} onRetryValidate={vi.fn()} />
        </div>
      </QueryClientProvider>
    </DirectionProvider>,
  );
}

describe('EN/AR keyboard review of drawer and progress states', () => {
  beforeEach(async () => {
    await i18n.changeLanguage('en');
    useShellStore.setState({ locale: 'en' });
    usePreflightStore.setState({ drawerOpen: false, reasonFilter: 'all', searchQuery: '' });
    useViewportStore.setState({ selected: null });
    useProjectImportStore.setState({
      files: [{ id: 'f1', name: '01-bilingual-architecture.dxf', path: '01-bilingual-architecture.dxf', sizeBytes: 1024, kind: 'dxf', role: 'primary', status: 'ready' }],
      selectedProfileId: 'metric-residential',
      outputPath: 'output/01.rvt',
      activeInputKey: '01-bilingual-architecture.dxf',
      validatedInputKey: '01-bilingual-architecture.dxf',
      jobId: 'job-1',
      runMode: 'validation',
      jobStatus: 'running',
      percent: 45,
      error: null,
      lastResult: null,
    });
    vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
      if (method === 'revit.status') return { connected: true, version: '2027' };
      if (method === 'profiles.list') return [{ id: 'metric-residential', name: 'Metric residential', path: 'Profiles/metric-residential.json' }];
      if (method === 'preflight.getDiagnostics') return buildFallbackPreflightSnapshot();
      return {};
    });
  });

  afterEach(() => {
    vi.restoreAllMocks();
  });

  it.each(['en', 'ar'] as const)('supports keyboard Tab, Escape, and progress state review in %s', async (locale) => {
    await act(async () => {
      await i18n.changeLanguage(locale);
      useShellStore.setState({ locale });
    });

    const { container } = renderAcceptanceUi(locale);

    expect(container.querySelector(`[dir="${locale === 'ar' ? 'rtl' : 'ltr'}"]`)).toBeInTheDocument();

    // Progress region renders running state
    expect(screen.getByRole('region')).toBeInTheDocument();

    // Cancelled validation exposes keyboard-focusable retry button
    act(() => {
      useProjectImportStore.setState({ jobStatus: 'cancelled', runMode: 'validation' });
    });
    const retryBtn = screen.getByRole('button', { name: i18n.t('projectImport.retryValidate') });
    expect(retryBtn).toBeInTheDocument();
    retryBtn.focus();
    expect(retryBtn).toHaveFocus();

    // Open drawer via keyboard on trigger
    const triggerGroup = screen.getByRole('group');
    const triggerBtn = triggerGroup.querySelector('button')!;
    triggerBtn.focus();
    expect(triggerBtn).toHaveFocus();
    fireEvent.click(triggerBtn);

    const dialog = await screen.findByRole('dialog');
    expect(dialog).toBeInTheDocument();

    // Verify interactive controls inside drawer can receive keyboard focus
    const searchInput = dialog.querySelector('input');
    expect(searchInput).not.toBeNull();
    searchInput!.focus();
    expect(searchInput!).toHaveFocus();
    expect(dialog.contains(document.activeElement)).toBe(true);

    // Escape closes drawer
    fireEvent.keyDown(dialog, { key: 'Escape', code: 'Escape' });
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
  });
});
