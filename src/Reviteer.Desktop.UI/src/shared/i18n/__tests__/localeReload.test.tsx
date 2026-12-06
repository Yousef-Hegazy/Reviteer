import { QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import { photinoBridge } from '@/shared/bridge/photinoBridge';

// The 3D viewport pulls in three.js / react-three-fiber. Hoisting this mock
// keeps the cold App import graph small enough to load well inside the test
// timeout; the locale behaviour under test does not depend on WebGL.
vi.mock('@/features/viewport-3d/components/ViewportCanvas', () => ({
  ViewportCanvas: () => <div data-testid="viewport-canvas" />,
}));

describe('Locale persistence across reload', () => {
  // First-time transform and evaluation of the full App import graph is slow
  // and is setup cost, not the behaviour under test. Pay it once here, under a
  // dedicated hook timeout, so the test body itself stays well inside 5s.
  beforeAll(async () => {
    await import('@/App');
  }, 60_000);

  beforeEach(() => {
    localStorage.clear();
    document.documentElement.classList.remove('dark', 'high-contrast-grid');
    document.documentElement.dir = 'ltr';
    document.documentElement.lang = 'en';
    Object.defineProperty(window, 'matchMedia', {
      writable: true,
      value: vi.fn().mockImplementation((query: string) => ({
        matches: false,
        media: query,
        onchange: null,
        addListener: vi.fn(),
        removeListener: vi.fn(),
        addEventListener: vi.fn(),
        removeEventListener: vi.fn(),
        dispatchEvent: vi.fn(),
      })),
    });
  });

  afterEach(() => {
    cleanup();
    vi.restoreAllMocks();
    vi.resetModules();
  });

  async function bootFreshSession() {
    vi.resetModules();
    const bridgeMod = await import('@/shared/bridge/photinoBridge');
    vi.spyOn(bridgeMod.photinoBridge, 'invoke').mockImplementation(async (method) => {
      if (method === 'ping') {
        return {
          status: 'ok',
          serverTimestampUtc: '2026-12-01T00:00:00Z',
          version: '0.1.0',
        };
      }
      if (method === 'environment.status') {
        return { autoCad: true, oda: true, winget: true };
      }
      if (method === 'revit.status') {
        return { connected: false };
      }
      if (method === 'profiles.list') {
        return [];
      }
      return undefined;
    });

    const i18nMod = await import('@/shared/i18n/i18n');
    const storeMod = await import('@/shared/stores/useShellStore');
    const queryMod = await import('@/shared/query/queryClient');
    const appMod = await import('@/App');

    const initialState = storeMod.useShellStore.getState();
    storeMod.applyLocaleToDocument(initialState.locale);

    const view = render(
      <QueryClientProvider client={queryMod.createQueryClient()}>
        <appMod.App />
      </QueryClientProvider>,
    );

    return {
      ...view,
      i18n: i18nMod.default,
      useShellStore: storeMod.useShellStore,
    };
  }

  it('persists Arabic choice across reload with Arabic text and rtl, then repeats for English', async () => {
    // 1. Initial load defaults to English LTR
    const session1 = await bootFreshSession();
    expect(screen.getByRole('button', { name: 'Workspace' })).toBeInTheDocument();
    expect(document.documentElement.dir).toBe('ltr');
    expect(document.documentElement.lang).toBe('en');
    expect(session1.i18n.language).toBe('en');

    // 2. Choose Arabic and verify storage + live UI
    fireEvent.keyDown(screen.getByRole('button', { name: 'Account & Settings' }), { key: 'Enter' });
    fireEvent.click(await screen.findByRole('menuitemradio', { name: 'العربية' }));
    expect(await screen.findByRole('button', { name: 'مساحة العمل' })).toBeInTheDocument();
    expect(document.documentElement.dir).toBe('rtl');
    expect(document.documentElement.lang).toBe('ar');
    expect(localStorage.getItem('reviteer-shell-preferences')).toContain('"locale":"ar"');
    session1.unmount();

    // 3. Simulate fresh browser reload starting from index.html defaults
    document.documentElement.dir = 'ltr';
    document.documentElement.lang = 'en';
    const session2 = await bootFreshSession();

    // First render must already use Arabic text, rtl dir, lang="ar", and DirectionProvider dir="rtl"
    expect(screen.getByRole('button', { name: 'مساحة العمل' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'الإعدادات' })).toBeInTheDocument();
    expect(document.documentElement.dir).toBe('rtl');
    expect(document.documentElement.lang).toBe('ar');
    expect(session2.i18n.language).toBe('ar');
    expect(session2.container.querySelector('[dir="rtl"]')).toBeInTheDocument();

    // 4. Choose English and verify storage + live UI
    fireEvent.keyDown(screen.getByRole('button', { name: 'الحساب والإعدادات' }), { key: 'Enter' });
    fireEvent.click(await screen.findByRole('menuitemradio', { name: 'English' }));
    await waitFor(() => expect(screen.getByRole('button', { name: 'Workspace' })).toBeInTheDocument());
    expect(document.documentElement.dir).toBe('ltr');
    expect(document.documentElement.lang).toBe('en');
    expect(localStorage.getItem('reviteer-shell-preferences')).toContain('"locale":"en"');
    session2.unmount();

    // 5. Simulate fresh browser reload from stale rtl attributes to prove saved English wins
    document.documentElement.dir = 'rtl';
    document.documentElement.lang = 'ar';
    const session3 = await bootFreshSession();

    expect(screen.getByRole('button', { name: 'Workspace' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Settings' })).toBeInTheDocument();
    expect(document.documentElement.dir).toBe('ltr');
    expect(document.documentElement.lang).toBe('en');
    expect(session3.i18n.language).toBe('en');
    expect(session3.container.querySelector('[dir="ltr"]')).toBeInTheDocument();
    session3.unmount();
    void photinoBridge;
  });
});
