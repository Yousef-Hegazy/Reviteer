import { create } from 'zustand';
import { persist } from 'zustand/middleware';
import type { LocaleCode } from '@/shared/stores/useShellStore';

export type ConversionMode = 'simplified' | 'advanced';

interface ConversionModeState {
  mode: ConversionMode;
  language: LocaleCode | null;
  setMode: (mode: ConversionMode) => void;
  setLanguage: (language: LocaleCode | null) => void;
}

export const useConversionMode = create<ConversionModeState>()(
  persist(
    (set) => ({
      mode: 'simplified',
      language: null,
      setMode: (mode) => set({ mode }),
      setLanguage: (language) => set({ language }),
    }),
    { name: 'reviteer-conversion-mode' },
  ),
);
