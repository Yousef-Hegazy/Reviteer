import { create } from 'zustand';
import { persist } from 'zustand/middleware';
import type { LocaleCode } from '@/shared/stores/useShellStore';

export type ConversionMode = 'simplified' | 'advanced';

interface ConversionModeState {
  mode: ConversionMode;
  language: LocaleCode | null;
  /** Last AI connection the user picked ('managed' or a profile id). */
  lastConnection: string | null;
  /** Provider keys the user has already allowed to receive review summaries. */
  consentedProviders: string[];
  /** Unsent composer text, kept so switching modes never loses it. */
  draftNote: string;
  setMode: (mode: ConversionMode) => void;
  setLanguage: (language: LocaleCode | null) => void;
  setLastConnection: (connection: string | null) => void;
  grantConsent: (providerKey: string) => void;
  setDraftNote: (note: string) => void;
}

export function providerConsentKey(provider: { providerKind: string; profileId?: string | null }) {
  return `${provider.providerKind}:${provider.profileId ?? ''}`;
}

export const useConversionMode = create<ConversionModeState>()(
  persist(
    (set) => ({
      mode: 'simplified',
      language: null,
      lastConnection: null,
      consentedProviders: [],
      draftNote: '',
      setMode: (mode) => set({ mode }),
      setLanguage: (language) => set({ language }),
      setLastConnection: (lastConnection) => set({ lastConnection }),
      grantConsent: (providerKey) => set((state) => state.consentedProviders.includes(providerKey)
        ? state
        : { consentedProviders: [...state.consentedProviders, providerKey] }),
      setDraftNote: (draftNote) => set({ draftNote }),
    }),
    {
      name: 'reviteer-conversion-mode',
      partialize: (state) => ({
        mode: state.mode,
        language: state.language,
        lastConnection: state.lastConnection,
        consentedProviders: state.consentedProviders,
      }),
    },
  ),
);
