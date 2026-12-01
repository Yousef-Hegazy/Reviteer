import { create } from 'zustand';
import type {
  ExceptionFilter,
  PreflightExceptionItem,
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
  excludedItemsById: Record<string, PreflightExceptionItem>;
  pendingScopeChanges: number;
  scopeSyncError: string | null;
  duplicatedWallTypes: Tier3WallTypeDuplication[];
  lastSavedProfileAlert: string | null;
  setDrawerOpen: (open: boolean) => void;
  setActiveTier: (tier: TierTab) => void;
  setReasonFilter: (filter: ExceptionFilter) => void;
  setSearchQuery: (query: string) => void;
  updateTier2Settings: (patch: Partial<Tier2Settings>) => void;
  recordOverride: (override: Tier1OverrideInput, affectedIds: string[]) => void;
  beginScopeChange: () => void;
  acknowledgeScopeChange: () => void;
  failScopeChange: (message: string) => void;
  stashExcludedItems: (items: readonly PreflightExceptionItem[]) => void;
  popRestoredItems: (ids: ReadonlySet<string>) => PreflightExceptionItem[];
  recordWallTypeDuplication: (duplication: Tier3WallTypeDuplication) => void;
  clearTemporaryMappings: () => void;
  resetAll: () => void;
}

export const usePreflightStore = create<PreflightStoreState>((set, get) => ({
  drawerOpen: false,
  activeTier: 'tier1',
  reasonFilter: 'all',
  searchQuery: '',
  tier2Settings: { ...DEFAULT_TIER2_SETTINGS },
  overridesByElementId: {},
  excludedItemsById: {},
  pendingScopeChanges: 0,
  scopeSyncError: null,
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
  beginScopeChange: () =>
    set((s) => ({
      pendingScopeChanges: s.pendingScopeChanges + 1,
      scopeSyncError: null,
    })),
  acknowledgeScopeChange: () =>
    set((s) => ({
      pendingScopeChanges: Math.max(0, s.pendingScopeChanges - 1),
      scopeSyncError: null,
    })),
  failScopeChange: (message) =>
    set((s) => ({
      pendingScopeChanges: Math.max(0, s.pendingScopeChanges - 1),
      scopeSyncError: message,
    })),
  stashExcludedItems: (items) =>
    set((s) => {
      if (items.length === 0) return s;
      const next = { ...s.excludedItemsById };
      for (const item of items) {
        next[item.elementId] = item;
      }
      return { excludedItemsById: next };
    }),
  popRestoredItems: (ids) => {
    const current = get().excludedItemsById;
    const restored: PreflightExceptionItem[] = [];
    const remaining: Record<string, PreflightExceptionItem> = {};
    for (const [id, item] of Object.entries(current)) {
      if (ids.has(id)) {
        restored.push(item);
      } else {
        remaining[id] = item;
      }
    }
    if (restored.length > 0) {
      set({ excludedItemsById: remaining });
    }
    return restored;
  },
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
      excludedItemsById: {},
      pendingScopeChanges: 0,
      scopeSyncError: null,
    }),
  resetAll: () =>
    set({
      reasonFilter: 'all',
      searchQuery: '',
      tier2Settings: { ...DEFAULT_TIER2_SETTINGS },
      overridesByElementId: {},
      excludedItemsById: {},
      pendingScopeChanges: 0,
      scopeSyncError: null,
      duplicatedWallTypes: [],
      lastSavedProfileAlert: null,
    }),
}));
