import '@/shared/i18n/i18n';
import i18n from '@/shared/i18n/i18n';
import { DirectionProvider } from '@radix-ui/react-direction';
import { QueryClientProvider } from '@tanstack/react-query';
import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { AmberExceptionDrawer } from '@/features/preflight-exceptions/components/AmberExceptionDrawer';
import { PreflightStatusTrigger } from '@/features/preflight-exceptions/components/PreflightStatusTrigger';
import { usePreflightStore } from '@/features/preflight-exceptions/store/usePreflightStore';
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

function renderPreflight(locale: 'en' | 'ar' = 'en') {
  const client = createQueryClient();
  const dir = locale === 'ar' ? 'rtl' : 'ltr';
  return render(
    <DirectionProvider dir={dir}>
      <QueryClientProvider client={client}>
        <div dir={dir}>
          <PreflightStatusTrigger />
          <AmberExceptionDrawer />
        </div>
      </QueryClientProvider>
    </DirectionProvider>,
  );
}

describe('PreflightExceptions', () => {
  beforeEach(async () => {
    await i18n.changeLanguage('en');
    useShellStore.setState({ locale: 'en' });
    usePreflightStore.getState().resetAll();
    usePreflightStore.setState({ drawerOpen: false, activeTier: 'tier1' });
    useViewportStore.setState({ selected: null, highlights: {} });
    vi.spyOn(photinoBridge, 'invoke').mockRejectedValue(new Error('browser fallback'));
  });

  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('opens the Sheet drawer from the traffic-light trigger and filters exceptions', async () => {
    renderPreflight('en');

    const trigger = await screen.findByRole('button', { name: /5 Exceptions/i });
    fireEvent.click(trigger);

    expect(await screen.findByText('Pre-Flight Exceptions')).toBeInTheDocument();
    expect(screen.getByText('w5')).toBeInTheDocument();
    expect(screen.getByText('column-1')).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: /Ambiguous \(1\)/i }));
    expect(screen.getByText('column-1')).toBeInTheDocument();
    expect(screen.queryByText('w5')).not.toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: /All \(5\)/i }));
    fireEvent.change(screen.getByPlaceholderText('Search layer or element ID...'), {
      target: { value: 'A-PARAPET' },
    });
    expect(screen.getByText('w4')).toBeInTheDocument();
    expect(screen.queryByText('column-1')).not.toBeInTheDocument();
  });

  it('syncs row selection with viewport store and applies/resets Tier 1 overrides', async () => {
    usePreflightStore.setState({ drawerOpen: true });
    renderPreflight('en');

    const rowCell = await screen.findByText('w5');
    fireEvent.click(rowCell);
    expect(useViewportStore.getState().selected).toBe('w5');

    fireEvent.click(screen.getByRole('button', { name: 'Apply to Element' }));

    await waitFor(() => {
      expect(useViewportStore.getState().highlights.w5).toBe('green');
    });
    expect(screen.getByText('4 Amber')).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: 'Reset Overrides' }));
    await waitFor(() => {
      expect(useViewportStore.getState().highlights.w5).toBe('amber');
    });
    expect(screen.getByText('5 Amber')).toBeInTheDocument();
  });

  it('supports Tier 2 tolerance updates and Tier 3 wall type duplication', async () => {
    usePreflightStore.setState({ drawerOpen: true, activeTier: 'tier2' });
    renderPreflight('en');

    const templateInput = await screen.findByLabelText('Revit Template (.rte)');
    fireEvent.change(templateInput, { target: { value: 'Najdi_Custom.rte' } });
    expect(usePreflightStore.getState().tier2Settings.templatePath).toBe('Najdi_Custom.rte');

    await act(async () => {
      usePreflightStore.setState({ activeTier: 'tier3' });
    });
    fireEvent.click(await screen.findByRole('button', { name: 'Duplicate & Save to Profile' }));

    await waitFor(() => {
      expect(usePreflightStore.getState().duplicatedWallTypes).toHaveLength(1);
    });
    expect(screen.getByText(/Saved Reviteer_Wall_/i)).toBeInTheDocument();
  });

  it('renders Arabic RTL layout with left-anchored Sheet and logical classes', async () => {
    await i18n.changeLanguage('ar');
    useShellStore.setState({ locale: 'ar' });
    usePreflightStore.setState({ drawerOpen: true });
    renderPreflight('ar');

    expect(await screen.findByText('استثناءات ما قبل البناء')).toBeInTheDocument();
    const dialog = screen.getByRole('dialog');
    expect(dialog.className).toContain('left-0');
    expect(dialog.className).toContain('text-start');
    const searchInput = screen.getByPlaceholderText('بحث بالطبقة أو العنصر...');
    expect(searchInput.className).toContain('ps-8');

    await act(async () => {
      usePreflightStore.setState({ activeTier: 'tier2' });
    });
    const floorPlansSwitch = await screen.findByRole('switch', { name: 'المساقط الأفقية' });
    const thumb = floorPlansSwitch.querySelector('[data-slot="switch-thumb"]');
    expect(thumb?.className).toContain('rtl:data-[state=checked]:-translate-x-[calc(100%-2px)]');
  });
});
