import { beforeEach, describe, expect, it } from 'vitest';
import { useShellStore } from '@/shared/stores/useShellStore';

describe('useShellStore', () => {
  beforeEach(() => {
    localStorage.clear();
    document.documentElement.classList.remove('dark');
    document.documentElement.dir = 'ltr';
    document.documentElement.lang = 'en';
    useShellStore.setState({
      theme: 'system',
      locale: 'en',
      cameraMode: '3d',
      activeView: 'workspace',
    });
  });

  it('syncs dark class on documentElement when theme changes', () => {
    useShellStore.getState().setTheme('dark');
    expect(useShellStore.getState().theme).toBe('dark');
    expect(document.documentElement.classList.contains('dark')).toBe(true);

    useShellStore.getState().setTheme('light');
    expect(document.documentElement.classList.contains('dark')).toBe(false);
  });

  it('syncs dir="rtl" and lang="ar" when switching to Arabic', () => {
    useShellStore.getState().setLocale('ar');
    expect(useShellStore.getState().locale).toBe('ar');
    expect(document.documentElement.dir).toBe('rtl');
    expect(document.documentElement.lang).toBe('ar');

    useShellStore.getState().setLocale('en');
    expect(document.documentElement.dir).toBe('ltr');
    expect(document.documentElement.lang).toBe('en');
  });

  it('switches activeView between workspace, standards, reports, and settings', () => {
    expect(useShellStore.getState().activeView).toBe('workspace');
    useShellStore.getState().setActiveView('standards');
    expect(useShellStore.getState().activeView).toBe('standards');
    useShellStore.getState().setActiveView('reports');
    expect(useShellStore.getState().activeView).toBe('reports');
    useShellStore.getState().setActiveView('settings');
    expect(useShellStore.getState().activeView).toBe('settings');
  });
});
