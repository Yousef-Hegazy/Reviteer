import '@/shared/i18n/i18n';
import { useEffect } from 'react';
import { QueryClientProvider } from '@tanstack/react-query';
import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { App } from '@/App';
import { useConversionMode } from '@/features/guided-conversion/store/useConversionMode';
import { useWorkspaceTabStore } from '@/features/health-shell/store/useWorkspaceTabStore';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import { photinoBridge } from '@/shared/bridge/photinoBridge';
import i18n from '@/shared/i18n/i18n';
import { createQueryClient } from '@/shared/query/queryClient';
import { useShellStore } from '@/shared/stores/useShellStore';

let viewportMounts = 0;
let viewportUnmounts = 0;

vi.mock('@/features/viewport-3d/components/ViewportCanvas', () => ({
  ViewportCanvas: () => {
    useEffect(() => {
      viewportMounts += 1;
      return () => {
        viewportUnmounts += 1;
      };
    }, []);
    return <div data-testid="viewport-canvas" />;
  },
}));

function renderApp() {
  return render(
    <QueryClientProvider client={createQueryClient()}>
      <App />
    </QueryClientProvider>,
  );
}

describe('App Shell navigation & ViewportCanvas persistence', () => {
  beforeEach(async () => {
    viewportMounts = 0;
    viewportUnmounts = 0;
    localStorage.clear();
    useWorkspaceTabStore.setState({ tab: 'chat' });
    useProjectImportStore.setState({ lastResult: null });
    useShellStore.setState({
      theme: 'light',
      locale: 'en',
      cameraMode: '3d',
      activeView: 'workspace',
    });
    await i18n.changeLanguage('en');

    vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
      if (method === 'ping') {
        return {
          status: 'ok',
          serverTimestampUtc: '2026-11-29T00:00:00Z',
          version: '0.1.0',
        };
      }
      if (method === 'environment.status') {
        return { autoCad: true, oda: true, winget: true };
      }
      if (method === 'profiles.list') {
        throw new Error("No browser mock registered for IPC method 'profiles.list'.");
      }
      return undefined;
    });
  });

  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('switches activeView across workspace, standards, reports, and settings without unmounting ViewportCanvas', async () => {
    renderApp();

    expect(screen.getByTestId('viewport-canvas')).toBeInTheDocument();
    expect(screen.getByTestId('workspace-view')).not.toHaveClass('hidden');
    expect(viewportMounts).toBe(1);
    expect(viewportUnmounts).toBe(0);

    fireEvent.click(screen.getByRole('button', { name: 'Standards' }));
    expect(useShellStore.getState().activeView).toBe('standards');
    expect(await screen.findByTestId('standards-view')).toBeInTheDocument();
    expect(screen.getByTestId('workspace-view')).toHaveClass('hidden');
    expect(viewportUnmounts).toBe(0);

    fireEvent.click(screen.getByRole('button', { name: 'Reports' }));
    expect(useShellStore.getState().activeView).toBe('reports');
    expect(screen.getByText('QA & Compliance Reports')).toBeInTheDocument();
    expect(screen.getByText('No build report yet')).toBeInTheDocument();
    expect(viewportUnmounts).toBe(0);

    fireEvent.click(screen.getByRole('button', { name: 'Settings' }));
    expect(useShellStore.getState().activeView).toBe('settings');
    expect(await screen.findByText('Converter tools')).toBeInTheDocument();
    expect(screen.getByTestId('workspace-view')).toHaveClass('hidden');
    expect(viewportMounts).toBe(1);
    expect(viewportUnmounts).toBe(0);

    fireEvent.click(screen.getByRole('button', { name: 'Workspace' }));
    expect(useShellStore.getState().activeView).toBe('workspace');
    expect(screen.getByTestId('workspace-view')).not.toHaveClass('hidden');
    expect(viewportMounts).toBe(1);
    expect(viewportUnmounts).toBe(0);
  });

  it('keeps the guided conversation mounted and its draft intact when switching to Advanced and back', async () => {
    useConversionMode.setState({ mode: 'simplified', draftNote: '' });
    renderApp();

    const note = await screen.findByPlaceholderText('Ask about layers, levels, or mappings…');
    fireEvent.change(note, { target: { value: 'Use level 2 as ground.' } });
    expect(screen.getByTestId('guided-pane')).not.toHaveClass('hidden');
    expect(screen.getByTestId('preview-pane')).toHaveClass('hidden');

    act(() => useConversionMode.getState().setMode('advanced'));
    expect(screen.getByTestId('guided-pane')).toHaveClass('hidden');
    expect(screen.getByTestId('preview-pane')).not.toHaveClass('hidden');
    expect(screen.getByPlaceholderText('Ask about layers, levels, or mappings…')).toBe(note);

    act(() => useConversionMode.getState().setMode('simplified'));
    expect(screen.getByTestId('guided-pane')).not.toHaveClass('hidden');
    expect(screen.getByPlaceholderText('Ask about layers, levels, or mappings…')).toHaveValue('Use level 2 as ground.');
  });

  it('shows the drawing preview only on its own tab in Guided mode without unmounting the canvas', async () => {
    useConversionMode.setState({ mode: 'simplified', draftNote: '' });
    renderApp();

    await screen.findByPlaceholderText('Ask about layers, levels, or mappings…');
    fireEvent.mouseDown(screen.getByRole('tab', { name: 'Drawing preview' }), { button: 0 });
    fireEvent.click(screen.getByRole('tab', { name: 'Drawing preview' }));
    expect(useWorkspaceTabStore.getState().tab).toBe('preview');
    expect(screen.getByTestId('preview-pane')).not.toHaveClass('hidden');
    expect(screen.getByTestId('guided-pane')).toHaveClass('hidden');
    expect(viewportUnmounts).toBe(0);
  });

  it('shows actual build pass counts in the Arabic report and filters by pass name', async () => {
    useShellStore.setState({ activeView: 'reports', locale: 'ar' });
    await i18n.changeLanguage('ar');
    useProjectImportStore.setState({
      lastResult: {
        warnings: [],
        build: {
          succeeded: true, outputRvtPath: 'C:/Models/site.rvt', warnings: [], errors: [],
          elapsedMs: 120, outcome: 'Partial',
          passes: [
            { passName: 'Walls', plannedCount: 5, createdCount: 4, skippedCount: 1, elapsedMs: 100, warnings: [], errors: [] },
            { passName: 'Doors', plannedCount: 2, createdCount: 2, skippedCount: 0, elapsedMs: 20, warnings: [], errors: [] },
          ],
        },
      },
    });

    renderApp();
    const report = screen.getByRole('region', { name: 'تقارير ضمان الجودة والامتثال' });
    expect(report.closest('[dir]')).toHaveAttribute('dir', 'rtl');
    expect(screen.getByText('site.rvt')).toBeInTheDocument();
    expect(screen.getByRole('row', { name: /Walls/ })).toBeInTheDocument();
    fireEvent.change(screen.getByRole('textbox', { name: 'تصفية علامة التبويب الحالية' }), { target: { value: 'doors' } });
    expect(screen.queryByRole('row', { name: /Walls/ })).not.toBeInTheDocument();
    expect(screen.getByRole('row', { name: /Doors/ })).toBeInTheDocument();
  });

  it('exposes host status and manual re-ping in popover and toggles EN/AR locale', async () => {
    renderApp();

    const statusTrigger = await screen.findByRole('button', { name: 'Host Status' });
    // Header stays calm: no technical badges or language/theme buttons outside menus.
    expect(screen.queryByText('Host Ready')).not.toBeInTheDocument();
    expect(screen.queryByText(/Revit 2027/)).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'ar' })).not.toBeInTheDocument();

    fireEvent.click(statusTrigger);
    expect(await screen.findByText('Host Ready')).toBeInTheDocument();
    expect(await screen.findByText(/0\.1\.0/)).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Ping Host' }));
    await waitFor(() =>
      expect(photinoBridge.invoke).toHaveBeenCalledWith('ping', expect.any(Object)),
    );
    fireEvent.keyDown(document.activeElement ?? document.body, { key: 'Escape' });

    fireEvent.keyDown(screen.getByRole('button', { name: 'Account & Settings' }), { key: 'Enter' });
    fireEvent.click(await screen.findByRole('menuitemradio', { name: 'العربية' }));
    await waitFor(() => expect(useShellStore.getState().locale).toBe('ar'));
    expect(document.documentElement.dir).toBe('rtl');
  });
});
