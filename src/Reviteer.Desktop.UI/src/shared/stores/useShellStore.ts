import { create } from 'zustand';
import { persist } from 'zustand/middleware';
import { applyTheme, type ThemeMode } from '@/shared/theme/applyTheme';

export type LocaleCode = 'en' | 'ar';
export type CameraMode = '2d' | '3d';

export interface ShellState {
  theme: ThemeMode;
  locale: LocaleCode;
  cameraMode: CameraMode;
  setTheme: (theme: ThemeMode) => void;
  setLocale: (locale: LocaleCode) => void;
  setCameraMode: (mode: CameraMode) => void;
}

export function applyLocaleToDocument(locale: LocaleCode): void {
  if (typeof document !== 'undefined') {
    document.documentElement.lang = locale;
    document.documentElement.dir = locale === 'ar' ? 'rtl' : 'ltr';
  }
}

export const useShellStore = create<ShellState>()(
  persist(
    (set) => ({
      theme: 'system',
      locale: 'en',
      cameraMode: '3d',
      setTheme: (theme) => {
        applyTheme(theme);
        set({ theme });
      },
      setLocale: (locale) => {
        applyLocaleToDocument(locale);
        set({ locale });
      },
      setCameraMode: (cameraMode) => {
        set({ cameraMode });
      },
    }),
    {
      name: 'reviteer-shell-preferences',
      onRehydrateStorage: () => (state) => {
        if (state) {
          applyTheme(state.theme);
          applyLocaleToDocument(state.locale);
        }
      },
    },
  ),
);
