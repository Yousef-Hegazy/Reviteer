import { create } from 'zustand';
import { persist } from 'zustand/middleware';

export const SIDEBAR_WIDTH = { min: 280, max: 520, default: 340 } as const;
export const GUIDED_WIDTH = { min: 320, max: 640, default: 480 } as const;

interface PaneLayoutState {
  sidebarWidth: number;
  guidedWidth: number;
  setSidebarWidth: (width: number) => void;
  setGuidedWidth: (width: number) => void;
}

const clamp = (value: number, range: { min: number; max: number }) =>
  Math.min(range.max, Math.max(range.min, Math.round(value)));

export const usePaneLayoutStore = create<PaneLayoutState>()(
  persist(
    (set) => ({
      sidebarWidth: SIDEBAR_WIDTH.default,
      guidedWidth: GUIDED_WIDTH.default,
      setSidebarWidth: (width) => set({ sidebarWidth: clamp(width, SIDEBAR_WIDTH) }),
      setGuidedWidth: (width) => set({ guidedWidth: clamp(width, GUIDED_WIDTH) }),
    }),
    { name: 'reviteer-pane-layout' },
  ),
);
