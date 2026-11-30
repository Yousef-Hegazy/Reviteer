import { create } from 'zustand';
import type {
  ExceptionFilter,
  Tier1OverrideInput,
  Tier2Settings,
  Tier3WallTypeDuplication,
  TierTab,
} from '@/features/preflight-exceptions/types';

export const DEFAULT_TIER2_SETTINGS: Tier2Settings = {
  templatePath: '',
  generateFloorPlans: true,
  generateElevations: true,
  generateSchedules: true,
  generateAnnotations: true,
  gapHealingToleranceMm: 15,
  wallPairingMaxThicknessMm: 450,
  angleSnapToleranceDeg: 1.5,
};

interface PreflightStoreState {
  drawerOpen: boolean;
  activeTier: TierTab;
  reasonFilter: ExceptionFilter;
  searchQuery: string;
  tier2Settings: Tier2Settings;
  overridesByElementId: Record<string, Tier1OverrideInput>;
  duplicatedWallTypes: Tier3WallTypeDuplication[];
  lastSavedProfileAlert: string | null;
  setDrawerOpen: (open: boolean) => void;
  setActiveTier: (tier: TierTab) => void;
  setReasonFilter: (filter: ExceptionFilter) => void;
  setSearchQuery: (query: string) => void;
  updateTier2Settings: (patch: Partial<Tier2Settings>) => void;
  recordOverride: (override: Tier1OverrideInput, affectedIds: string[]) => void;
  recordWallTypeDuplication: (duplication: Tier3WallTypeDuplication) => void;
  clearTemporaryMappings: () => void;
  resetAll: () => void;
}

export const usePreflightStore = create<PreflightStoreState>((set) => ({
  drawerOpen: false,
  activeTier: 'tier1',
  reasonFilter: 'all',
  searchQuery: '',
  tier2Settings: { ...DEFAULT_TIER2_SETTINGS },
  overridesByElementId: {},
  duplicatedWallTypes: [],
  lastSavedProfileAlert: null,
  setDrawerOpen: (drawerOpen) => set({ drawerOpen }),
  setActiveTier: (activeTier) => set({ activeTier }),
  setReasonFilter: (reasonFilter) => set({ reasonFilter }),
  setSearchQuery: (searchQuery) => set({ searchQuery }),
  updateTier2Settings: (patch) =>
    set((s) => ({ tier2Settings: { ...s.tier2Settings, ...patch } })),
  recordOverride: (override, affectedIds) =>
    set((s) => {
      const next = { ...s.overridesByElementId };
      for (const id of affectedIds) {
        next[id] = { ...override, elementId: id };
      }
      return { overridesByElementId: next };
    }),
  recordWallTypeDuplication: (duplication) =>
    set((s) => ({
      duplicatedWallTypes: [...s.duplicatedWallTypes, duplication],
      lastSavedProfileAlert: `${duplication.newWallTypeName} (${duplication.thicknessMm} mm) → ${duplication.profileName}`,
    })),
  clearTemporaryMappings: () =>
    set({
      reasonFilter: 'all',
      searchQuery: '',
      overridesByElementId: {},
    }),
  resetAll: () =>
    set({
      reasonFilter: 'all',
      searchQuery: '',
      tier2Settings: { ...DEFAULT_TIER2_SETTINGS },
      overridesByElementId: {},
      duplicatedWallTypes: [],
      lastSavedProfileAlert: null,
    }),
}));
