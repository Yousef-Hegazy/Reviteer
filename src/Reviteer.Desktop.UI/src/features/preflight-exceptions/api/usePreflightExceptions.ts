import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { previewFixture } from '@/features/viewport-3d/api/previewFixture';
import { useViewportStore } from '@/features/viewport-3d/store/useViewportStore';
import { usePreflightStore } from '@/features/preflight-exceptions/store/usePreflightStore';
import type {
  PreflightDiagnosticsSnapshot,
  PreflightExceptionItem,
  Tier1OverrideInput,
  Tier2Settings,
  Tier3WallTypeDuplication,
} from '@/features/preflight-exceptions/types';
import { isNativeHost, photinoBridge } from '@/shared/bridge/photinoBridge';

export const PREFLIGHT_QUERY_KEY = ['preflight', 'diagnostics'] as const;

export const DEFAULT_PREFLIGHT_ITEMS: PreflightExceptionItem[] = [
  {
    id: 'ex-w5',
    elementId: 'w5',
    cadLayer: 'A-WALL-TEMP',
    severity: 'amber',
    reasonCode: 'UNMAPPED_LAYER',
    suggestedCategory: 'Walls',
    suggestedFamily: 'Basic Wall: Interior 150mm',
    levelName: 'Level 01 Ground',
    defaultHeightMm: 3200,
    defaultSillMm: 0,
    detectedThicknessMm: 150,
  },
  {
    id: 'ex-col1',
    elementId: 'column-1',
    cadLayer: 'S-COLS-MISC',
    severity: 'amber',
    reasonCode: 'AMBIGUOUS_MAPPING',
    suggestedCategory: 'Columns',
    suggestedFamily: 'Concrete-Rectangular-Column 400x400',
    levelName: 'Level 01 Ground',
    defaultHeightMm: 3200,
    defaultSillMm: 0,
  },
  {
    id: 'ex-w6',
    elementId: 'w6',
    cadLayer: 'A-WALL-TEMP',
    severity: 'amber',
    reasonCode: 'UNMAPPED_LAYER',
    suggestedCategory: 'Walls',
    suggestedFamily: 'Basic Wall: Interior 150mm',
    levelName: 'Level 01 Ground',
    defaultHeightMm: 3200,
    defaultSillMm: 0,
    detectedThicknessMm: 150,
  },
  {
    id: 'ex-win1',
    elementId: 'window-1',
    cadLayer: 'A-GLAZ-CW',
    severity: 'amber',
    reasonCode: 'FALLBACK_FAMILY',
    suggestedCategory: 'Windows',
    suggestedFamily: 'Fixed Window 1800x1400',
    levelName: 'Level 01 Ground',
    defaultHeightMm: 1400,
    defaultSillMm: 900,
  },
  {
    id: 'ex-w4',
    elementId: 'w4',
    cadLayer: 'A-PARAPET',
    severity: 'amber',
    reasonCode: 'DEVIATION',
    suggestedCategory: 'Walls',
    suggestedFamily: 'Najdi Parapet 235mm',
    levelName: 'Level 01 Ground',
    defaultHeightMm: 1200,
    defaultSillMm: 0,
    detectedThicknessMm: 235,
  },
];

export function buildFallbackPreflightSnapshot(): PreflightDiagnosticsSnapshot {
  const readyBase = Object.values(previewFixture.diagnostics ?? {}).filter((s) => s === 'green').length;
  return {
    readyCount: Math.max(readyBase, 6),
    amberCount: DEFAULT_PREFLIGHT_ITEMS.length,
    redCount: 0,
    items: DEFAULT_PREFLIGHT_ITEMS.map((item) => ({ ...item })),
  };
}

export async function loadPreflightDiagnostics(): Promise<PreflightDiagnosticsSnapshot> {
  try {
    const snapshot = await photinoBridge.invoke<PreflightDiagnosticsSnapshot>(
      'preflight.getDiagnostics',
      undefined,
      3000,
    );
    if (snapshot && Array.isArray(snapshot.items)) {
      return snapshot;
    }
  } catch (error) {
    if (isNativeHost()) throw error;
  }
  return buildFallbackPreflightSnapshot();
}

export function usePreflightDiagnosticsQuery() {
  return useQuery({
    queryKey: PREFLIGHT_QUERY_KEY,
    queryFn: loadPreflightDiagnostics,
    staleTime: Infinity,
  });
}

export function useApplyTier1OverrideMutation() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: async (input: Tier1OverrideInput) => {
      try {
        await photinoBridge.invoke('preflight.applyOverride', input, 120_000);
      } catch (error) {
        if (isNativeHost()) throw error;
      }
      return input;
    },
    onSuccess: (input) => {
      const affectedIds: string[] = [];
      queryClient.setQueryData<PreflightDiagnosticsSnapshot>(PREFLIGHT_QUERY_KEY, (prev) => {
        if (!prev) return prev;
        const nextItems = prev.items.map((item) => {
          const matches = input.applyToLayer
            ? item.cadLayer.toLowerCase() === input.cadLayer.toLowerCase()
            : item.elementId === input.elementId;
          if (!matches) return item;
          affectedIds.push(item.elementId);
          return {
            ...item,
            severity: 'green' as const,
            reasonCode: 'READY' as const,
            suggestedCategory: input.category,
            suggestedFamily: input.family,
            levelName: input.levelName,
            defaultHeightMm: input.heightMm,
            defaultSillMm: input.sillMm,
            resolved: true,
          };
        });
        const amberCount = nextItems.filter((i) => i.severity === 'amber').length;
        const redCount = nextItems.filter((i) => i.severity === 'red').length;
        const resolvedCount = nextItems.filter((i) => i.resolved).length;
        const baseReady = prev.readyCount - prev.items.filter((i) => i.resolved).length;
        return {
          readyCount: Math.max(0, baseReady + resolvedCount),
          amberCount,
          redCount,
          items: nextItems,
        };
      });

      const viewport = useViewportStore.getState();
      const idsToHighlight = affectedIds.length > 0 ? affectedIds : [input.elementId];
      for (const id of idsToHighlight) {
        viewport.setHighlight(id, 'green');
      }
      usePreflightStore.getState().recordOverride(input, idsToHighlight);
      if (isNativeHost()) {
        void queryClient.invalidateQueries({ queryKey: PREFLIGHT_QUERY_KEY });
        void queryClient.invalidateQueries({ queryKey: ['viewport', 'preview'] });
      }
    },
  });
}

export function useApplyTier2SettingsMutation() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: async (settings: Tier2Settings) => {
      try {
        await photinoBridge.invoke('preflight.updateTolerances', settings, 120_000);
      } catch (error) {
        if (isNativeHost()) throw error;
      }
      return settings;
    },
    onSuccess: (settings) => {
      usePreflightStore.getState().updateTier2Settings(settings);
      if (isNativeHost()) {
        void queryClient.invalidateQueries({ queryKey: PREFLIGHT_QUERY_KEY });
        void queryClient.invalidateQueries({ queryKey: ['viewport', 'preview'] });
      }
    },
  });
}

export function useDuplicateWallTypeMutation() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: async (duplication: Tier3WallTypeDuplication) => {
      try {
        await photinoBridge.invoke('preflight.duplicateWallType', duplication, 120_000);
      } catch (error) {
        if (isNativeHost()) throw error;
      }
      return duplication;
    },
    onSuccess: (duplication) => {
      usePreflightStore.getState().recordWallTypeDuplication(duplication);
      if (isNativeHost()) {
        void queryClient.invalidateQueries({ queryKey: PREFLIGHT_QUERY_KEY });
        void queryClient.invalidateQueries({ queryKey: ['viewport', 'preview'] });
      }
    },
  });
}

export function useResetOverridesMutation() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: async () => {
      try {
        await photinoBridge.invoke('preflight.resetOverrides', undefined, 120_000);
      } catch (error) {
        if (isNativeHost()) throw error;
      }
      return isNativeHost() ? loadPreflightDiagnostics() : buildFallbackPreflightSnapshot();
    },
    onSuccess: (fresh) => {
      queryClient.setQueryData(PREFLIGHT_QUERY_KEY, fresh);
      const viewport = useViewportStore.getState();
      for (const item of fresh.items) {
        viewport.setHighlight(item.elementId, item.severity);
      }
      usePreflightStore.getState().resetAll();
      if (isNativeHost()) void queryClient.invalidateQueries({ queryKey: ['viewport', 'preview'] });
    },
  });
}
