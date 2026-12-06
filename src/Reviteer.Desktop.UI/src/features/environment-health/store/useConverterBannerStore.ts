import { create } from 'zustand';
import { persist } from 'zustand/middleware';

interface ConverterBannerState {
  dismissed: boolean;
  dismiss: () => void;
  reset: () => void;
}

/** Persists the dismissal of the inline "converter needed" notice across launches. */
export const useConverterBannerStore = create<ConverterBannerState>()(
  persist(
    (set) => ({
      dismissed: false,
      dismiss: () => set({ dismissed: true }),
      reset: () => set({ dismissed: false }),
    }),
    { name: 'reviteer-converter-banner' },
  ),
);
