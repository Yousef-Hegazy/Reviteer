import '@/shared/i18n/i18n';
import { QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { useConverterBannerStore } from '@/features/environment-health/store/useConverterBannerStore';
import { ConversionModeSelect } from '@/features/guided-conversion/components/ConversionModeSelect';
import { useConversionMode } from '@/features/guided-conversion/store/useConversionMode';
import { ResizablePane } from '@/features/health-shell/components/ResizablePane';
import { StatusPopover } from '@/features/health-shell/components/StatusPopover';
import { usePaneLayoutStore } from '@/features/health-shell/store/usePaneLayoutStore';
import { photinoBridge } from '@/shared/bridge/photinoBridge';
import i18n from '@/shared/i18n/i18n';
import { createQueryClient } from '@/shared/query/queryClient';

function renderWithQuery(ui: React.ReactNode) {
  return render(<QueryClientProvider client={createQueryClient()}>{ui}</QueryClientProvider>);
}

beforeEach(async () => {
  localStorage.clear();
  await i18n.changeLanguage('en');
});
afterEach(() => vi.restoreAllMocks());

describe('status popover', () => {
  it('shows a checking state for Revit (never "not open") until the first answer, then launches Revit on click', async () => {
    let resolveRevit: (value: unknown) => void = () => undefined;
    const invoke = vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
      if (method === 'ping') return { status: 'ok', serverTimestampUtc: 'x', version: '1.0.0' };
      if (method === 'environment.status') return { autoCad: false, oda: false, winget: true };
      if (method === 'revit.status') return new Promise((resolve) => (resolveRevit = resolve));
      return { launched: true, alreadyRunning: false };
    });
    // Browser (non-native) mode short-circuits revit.status, so force the bridge path.
    vi.spyOn(await import('@/shared/bridge/photinoBridge'), 'isNativeHost').mockReturnValue(true);

    renderWithQuery(<StatusPopover />);
    fireEvent.click(screen.getByRole('button', { name: 'Host Status' }));

    expect(await screen.findByText('Revit')).toBeInTheDocument();
    expect(screen.getAllByText('Checking...').length).toBeGreaterThan(0);
    expect(screen.queryByText('Not open')).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Open Revit' })).not.toBeInTheDocument();

    resolveRevit({ connected: false, state: 'revit_not_running' });
    fireEvent.click(await screen.findByRole('button', { name: 'Open Revit' }));
    await waitFor(() => expect(invoke).toHaveBeenCalledWith('revit.launch', undefined, 15000));
    expect(screen.getByRole('button', { name: 'Install converter' })).toBeInTheDocument();
  });
});

describe('conversion mode switch', () => {
  it('defaults new users to Guided and switches via a segmented control', () => {
    expect(useConversionMode.getState().mode).toBe('simplified');
    render(<ConversionModeSelect />);
    expect(screen.getByRole('tab', { name: /Guided/ })).toHaveAttribute('aria-selected', 'true');
    fireEvent.mouseDown(screen.getByRole('tab', { name: /Advanced/ }));
    expect(useConversionMode.getState().mode).toBe('advanced');
    useConversionMode.setState({ mode: 'simplified' });
  });
});

describe('resizable panes and banner dismissal', () => {
  it('resizes with the keyboard, clamped, and flips direction in RTL', () => {
    usePaneLayoutStore.setState({ sidebarWidth: 340 });
    const { rerender } = render(
      <ResizablePane
        side="start"
        width={340}
        min={280}
        max={520}
        label="resize"
        rtl={false}
        onWidthChange={(w) => usePaneLayoutStore.getState().setSidebarWidth(w)}
      >
        <div />
      </ResizablePane>,
    );
    fireEvent.keyDown(screen.getByRole('separator'), { key: 'ArrowRight' });
    expect(usePaneLayoutStore.getState().sidebarWidth).toBe(356);
    rerender(
      <ResizablePane
        side="start"
        width={340}
        min={280}
        max={520}
        label="resize"
        rtl
        onWidthChange={(w) => usePaneLayoutStore.getState().setSidebarWidth(w)}
      >
        <div />
      </ResizablePane>,
    );
    fireEvent.keyDown(screen.getByRole('separator'), { key: 'ArrowRight' });
    expect(usePaneLayoutStore.getState().sidebarWidth).toBe(324);
    usePaneLayoutStore.getState().setSidebarWidth(9999);
    expect(usePaneLayoutStore.getState().sidebarWidth).toBe(520);
  });

  it('persists converter banner dismissal', () => {
    useConverterBannerStore.getState().dismiss();
    expect(localStorage.getItem('reviteer-converter-banner')).toContain('"dismissed":true');
    useConverterBannerStore.getState().reset();
  });
});
