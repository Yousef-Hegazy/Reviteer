import '@/shared/i18n/i18n';
import { useEffect } from 'react';
import { QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { App } from '@/App';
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
    expect(screen.getByText('Standards Profile Manager')).toBeInTheDocument();
    expect(screen.getByText('Arriving in #33')).toBeInTheDocument();
    expect(screen.getByTestId('workspace-view')).toHaveClass('hidden');
    expect(viewportUnmounts).toBe(0);

    fireEvent.click(screen.getByRole('button', { name: 'Reports' }));
    expect(useShellStore.getState().activeView).toBe('reports');
    expect(screen.getByText('QA & Compliance Reports')).toBeInTheDocument();
    expect(screen.getByText('Arriving in #38')).toBeInTheDocument();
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

  it('exposes host status and manual re-ping in popover and toggles EN/AR locale', async () => {
    renderApp();

    const statusTrigger = await screen.findByRole('button', { name: 'Host Status' });
    await waitFor(() => expect(statusTrigger).toHaveTextContent('Host Ready'));

    fireEvent.click(statusTrigger);
    expect(await screen.findByText('0.1.0')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Ping Host' }));
    await waitFor(() =>
      expect(photinoBridge.invoke).toHaveBeenCalledWith('ping', expect.any(Object)),
    );

    fireEvent.click(screen.getByRole('button', { name: 'ar' }));
    await waitFor(() => expect(useShellStore.getState().locale).toBe('ar'));
    expect(document.documentElement.dir).toBe('rtl');
  });
});
