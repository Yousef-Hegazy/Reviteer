import '@/shared/i18n/i18n';
import { DirectionProvider } from '@radix-ui/react-direction';
import { QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { SettingsView } from '@/features/settings/components/SettingsView';
import { photinoBridge } from '@/shared/bridge/photinoBridge';
import i18n from '@/shared/i18n/i18n';
import { createQueryClient } from '@/shared/query/queryClient';
import { useShellStore } from '@/shared/stores/useShellStore';

function renderSettings() {
  const dir = useShellStore.getState().locale === 'ar' ? 'rtl' : 'ltr';
  return render(
    <DirectionProvider dir={dir}>
      <QueryClientProvider client={createQueryClient()}>
        <SettingsView />
      </QueryClientProvider>
    </DirectionProvider>,
  );
}

describe('SettingsView bilingual & theme polish', () => {
  beforeEach(async () => {
    localStorage.clear();
    document.documentElement.classList.remove('dark', 'high-contrast-grid');
    document.documentElement.dir = 'ltr';
    document.documentElement.lang = 'en';
    useShellStore.setState({
      theme: 'light',
      locale: 'en',
      cameraMode: '3d',
      activeView: 'settings',
      arabicCadNormalization: true,
      highContrastGrid: false,
    });
    await i18n.changeLanguage('en');

    vi.spyOn(photinoBridge, 'invoke').mockResolvedValue({
      autoCad: true,
      oda: false,
      winget: true,
    });
  });

  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('shows a capture indicator only while AI response capture is enabled', async () => {
    vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method: string) =>
      method === 'diagnostics.aiTraceStatus'
        ? { enabled: true }
        : { autoCad: true, oda: false, winget: true },
    );
    renderSettings();
    expect(await screen.findByText('AI response capture is on')).toBeInTheDocument();
  });

  it('switches between English LTR and Arabic RTL via RadioGroup and updates document attributes', async () => {
    renderSettings();

    expect(screen.getByText('Application Settings')).toBeInTheDocument();
    const arRadio = screen.getByRole('radio', { name: /العربية/i });
    fireEvent.click(arRadio);

    expect(useShellStore.getState().locale).toBe('ar');
    expect(document.documentElement.dir).toBe('rtl');
    expect(document.documentElement.lang).toBe('ar');
    expect(await screen.findByText('إعدادات التطبيق')).toBeInTheDocument();
  });

  it('switches Light/Dark/System themes and toggles high-contrast viewport grid', () => {
    renderSettings();

    fireEvent.click(screen.getByRole('radio', { name: /Dark Mode/i }));
    expect(useShellStore.getState().theme).toBe('dark');
    expect(document.documentElement.classList.contains('dark')).toBe(true);

    fireEvent.click(screen.getByRole('radio', { name: /Light Mode/i }));
    expect(useShellStore.getState().theme).toBe('light');
    expect(document.documentElement.classList.contains('dark')).toBe(false);

    const gridSwitch = screen.getByRole('switch', {
      name: /High-Contrast Viewport Grid/i,
    });
    fireEvent.click(gridSwitch);
    expect(useShellStore.getState().highContrastGrid).toBe(true);
    expect(document.documentElement.classList.contains('high-contrast-grid')).toBe(true);
  });
});
