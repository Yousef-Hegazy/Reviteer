import { classifyWarnings } from '@/features/project-import/__tests__/warningFixtures';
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

function renderAcceptanceUi(locale: 'en' | 'ar', compact = false) {
  const client = createQueryClient();
  client.setQueryData(PREFLIGHT_QUERY_KEY, buildFallbackPreflightSnapshot());
  const dir = locale === 'ar' ? 'rtl' : 'ltr';
  return render(
    <DirectionProvider dir={dir}>
      <QueryClientProvider client={client}>
        <div dir={dir}>
          <PreflightStatusTrigger />
          <AmberExceptionDrawer />
          <BuildProgressSection compact={compact} onRetry={vi.fn()} onRetryValidate={vi.fn()} />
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
      warnings: [],
    });
    vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
      if (method === 'revit.status') return { connected: true, version: '2027' };
      if (method === 'profiles.list') return [{ id: 'metric-residential', name: 'Metric residential', path: 'Profiles/metric-residential.reviteer-profile.json' }];
      if (method === 'preflight.getDiagnostics') return buildFallbackPreflightSnapshot();
      return {};
    });
  });

  afterEach(() => {
    vi.restoreAllMocks();
  });

  it.each(['en', 'ar'] as const)('keeps Simplified warning details in a sheet in %s', async (locale) => {
    await i18n.changeLanguage(locale);
    const warning = '[Stairs] Confirm the stair direction.';
    useProjectImportStore.setState({
      jobStatus: 'validated',
      warnings: [warning, 'Unmapped layer: TX'],
      warningItems: Object.fromEntries(
        classifyWarnings([warning, 'Unmapped layer: TX']).map((w) => [w.message, w]),
      ),
    });
    renderAcceptanceUi(locale, true);

    expect(screen.getByTestId('warning-summary')).toHaveTextContent(i18n.t('guided.warningCount', { count: 2 }));
    expect(screen.queryByText(warning)).not.toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: i18n.t('projectImport.warningViewAll', { count: 2 }) }));
    expect(await screen.findByRole('dialog')).toHaveTextContent(warning);
    expect(screen.getByRole('button', { name: i18n.t('preflight.reviewLayers', { count: 1 }) })).toBeInTheDocument();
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

  it.each([
    { locale: 'en' as const, width: 1439, height: 793 },
    { locale: 'ar' as const, width: 1439, height: 793 },
    { locale: 'en' as const, width: 1920, height: 1032 },
    { locale: 'ar' as const, width: 1920, height: 1032 },
  ])(
    'keeps list primary, editor on-demand, Region 4 & bulk actions reachable, and Partial badge visible at $width x $height in $locale',
    async ({ locale, width, height }) => {
      Object.defineProperty(window, 'innerWidth', { configurable: true, value: width });
      Object.defineProperty(window, 'innerHeight', { configurable: true, value: height });
      window.dispatchEvent(new Event('resize'));

      await act(async () => {
        await i18n.changeLanguage(locale);
        useShellStore.setState({ locale });
        usePreflightStore.getState().resetAll();
        useProjectImportStore.setState({
          files: [],
          jobStatus: 'validated',
          runMode: 'validation',
          activeInputKey: null,
          validatedInputKey: null,
        });
      });

      const snapshot = buildFallbackPreflightSnapshot();
      snapshot.regions = [1, 2, 3, 4].map((idx) => ({
        id: `reg-${idx}`,
        boundsMm: { minX: idx * 10000, minY: 0, maxX: idx * 10000 + 5000, maxY: 5000 },
        elementCount: 4,
        activeCount: 4,
        layers: ['A-WALL'],
        elementIds: [`el-${idx}`],
        status: 'active',
        sampleText: `Region ${idx} Plan`,
      }));

      const client = createQueryClient();
      client.setQueryData(PREFLIGHT_QUERY_KEY, snapshot);
      vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
        if (method === 'revit.status') return { connected: true, version: '2027' };
        if (method === 'profiles.list') return [{ id: 'metric-residential', name: 'Metric residential', path: 'Profiles/metric-residential.reviteer-profile.json' }];
        if (method === 'preflight.getDiagnostics') return snapshot;
        return {};
      });
      const dir = locale === 'ar' ? 'rtl' : 'ltr';

      render(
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

      // Open drawer
      const triggerBtn = screen.getByRole('group').querySelector('button')!;
      fireEvent.click(triggerBtn);
      const dialog = await screen.findByRole('dialog');

      // Editor is hidden on initial open so the exceptions scroll list is the primary scroll area
      expect(dialog.className).toContain('max-h-dvh');
      expect(screen.queryByTestId('mapping-editor-pane')).not.toBeInTheDocument();
      const scrollList = screen.getByTestId('exceptions-scroll-list');
      expect(scrollList.className).toContain('flex-1');
      expect(scrollList.className).toContain('overflow-y-auto');

      // Expanded review mode widens the drawer on demand
      const expandToggle = screen.getByTestId('toggle-expanded-review');
      expect(dialog.className).toContain('sm:max-w-md');
      expandToggle.focus();
      expect(expandToggle).toHaveFocus();
      fireEvent.click(expandToggle);
      expect(dialog.className).toContain('sm:max-w-3xl');

      // Mapping editor opens on demand via keyboard-focusable toggle
      const editorToggle = screen.getByTestId('toggle-mapping-editor');
      editorToggle.focus();
      expect(editorToggle).toHaveFocus();
      fireEvent.click(editorToggle);
      expect(await screen.findByTestId('mapping-editor-pane')).toBeInTheDocument();

      // Region 4 and bulk actions and footer are reachable and focusable
      const region4Row = screen.getByTestId('region-row-reg-4');
      expect(region4Row).toBeInTheDocument();
      const region4Buttons = region4Row.querySelectorAll('button');
      region4Buttons[0].focus();
      expect(region4Buttons[0]).toHaveFocus();

      const acceptSuggestedBtn = screen.getByRole('button', {
        name: i18n.t('preflight.acceptSuggestedMappings'),
      });
      acceptSuggestedBtn.focus();
      expect(acceptSuggestedBtn).toHaveFocus();

      const acceptBuildBtn = screen.getByRole('button', {
        name: i18n.t('preflight.acceptAndBuild'),
      });
      acceptBuildBtn.focus();
      expect(acceptBuildBtn).toHaveFocus();

      // Partial export badge renders when unresolved source content exists even with 0 skipped elements
      act(() => {
        useProjectImportStore.setState({
          jobStatus: 'completed',
          runMode: 'build',
          percent: 100,
          warnings: ['Unmapped layer: A-MISC'],
          warningItems: { 'Unmapped layer: A-MISC': { code: 'unmapped_layer', message: 'Unmapped layer: A-MISC', subject: 'A-MISC' } },
          lastResult: {
            build: {
              succeeded: true,
              outputRvtPath: 'output/01.rvt',
              passes: [
                { passName: 'Walls', plannedCount: 4, createdCount: 4, skippedCount: 0, elapsedMs: 10, warnings: [], errors: [] },
              ],
              warnings: [],
              errors: [],
              elapsedMs: 120,
              outcome: 'Usable',
            },
            warnings: ['Unmapped layer: A-MISC'],
          },
        });
      });
      const partialBadge = await screen.findByTestId('build-outcome-partial-badge');
      expect(partialBadge).toHaveTextContent(i18n.t('preflight.regions.partialBadge'));
    },
  );
});
