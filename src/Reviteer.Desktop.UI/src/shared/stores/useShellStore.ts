import { create } from 'zustand';
import { persist } from 'zustand/middleware';
import { applyTheme, type ThemeMode } from '@/shared/theme/applyTheme';

export type LocaleCode = 'en' | 'ar';
export type CameraMode = '2d' | '3d';
export type ShellView = 'workspace' | 'standards' | 'reports' | 'settings';

export interface ShellState {
  theme: ThemeMode;
  locale: LocaleCode;
  cameraMode: CameraMode;
  activeView: ShellView;
  setTheme: (theme: ThemeMode) => void;
  setLocale: (locale: LocaleCode) => void;
  setCameraMode: (mode: CameraMode) => void;
  setActiveView: (view: ShellView) => void;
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
      activeView: 'workspace',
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
      setActiveView: (activeView) => {
        set({ activeView });
      },
    }),
    {
      name: 'reviteer-shell-preferences',
      partialize: (state) => ({
        theme: state.theme,
        locale: state.locale,
        cameraMode: state.cameraMode,
      }),
      onRehydrateStorage: () => (state) => {
        if (state) {
          applyTheme(state.theme);
          applyLocaleToDocument(state.locale);
        }
      },
    },
  ),
);
