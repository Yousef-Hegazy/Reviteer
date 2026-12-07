import { create } from 'zustand';

export type WorkspaceTab = 'chat' | 'preview';

interface WorkspaceTabState {
  tab: WorkspaceTab;
  setTab: (tab: WorkspaceTab) => void;
}

export const useWorkspaceTabStore = create<WorkspaceTabState>()((set) => ({
  tab: 'chat',
  setTab: (tab) => set({ tab }),
}));
