import { type QueryClient, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { DEFAULT_FIRM_PROFILES } from '@/features/project-import/api/presets';
import { validateConversionInputs } from '@/features/project-import/api/projectImportIpc';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import type { ConversionStartRequest, FirmProfileOption } from '@/features/project-import/types';
import {
  BUILDING_SUGGESTION_CATEGORIES,
  buildFallbackPreflightSnapshot,
  DEFAULT_FAMILY_BY_CATEGORY,
  DEFAULT_PREFLIGHT_ITEMS,
} from '@/features/preflight-exceptions/api/preflightFixtures';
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
import { queryKeys } from '@/shared/query/queryClient';

export {
  BUILDING_SUGGESTION_CATEGORIES,
  buildFallbackPreflightSnapshot,
  DEFAULT_FAMILY_BY_CATEGORY,
  DEFAULT_PREFLIGHT_ITEMS,
};

export const PREFLIGHT_QUERY_KEY = ['preflight', 'diagnostics'] as const;

function buildActiveValidationRequest(queryClient: QueryClient): ConversionStartRequest | null {
  const { files, selectedProfileId, outputPath } = useProjectImportStore.getState();
  if (files.length === 0) return null;
  const profiles =
    queryClient.getQueryData<readonly FirmProfileOption[]>(queryKeys.projectImport.profiles()) ??
    DEFAULT_FIRM_PROFILES;
  const profile = profiles.find((p) => p.id === selectedProfileId) ?? profiles[0];
  if (!profile) return null;
  return {
    cadPaths: files.map((file) => file.path),
    profilePath: profile.path,
    templatePath: profile.templatePath,
    outputPath,
  };
}

async function revalidateAfterOverride(
  queryClient: QueryClient,
  syncedWithHost: boolean,
  affectedLayers?: readonly string[],
): Promise<void> {
  if (affectedLayers && affectedLayers.length > 0) {
    useProjectImportStore.getState().clearUnmappedWarnings(affectedLayers);
  }
  if (!syncedWithHost) return;

  const request = buildActiveValidationRequest(queryClient);
  if (request) {
    try {
      const outcome = await validateConversionInputs(request);
      useProjectImportStore.getState().finishValidation(outcome);
    } catch {
      // Backend override handlers already re-ran ValidateAsync on the active PreviewSession.
    }
  }

  await Promise.all([
    queryClient.invalidateQueries({ queryKey: PREFLIGHT_QUERY_KEY }),
    queryClient.invalidateQueries({ queryKey: ['viewport', 'preview'] }),
  ]);
}

function buildSuggestedOverride(item: PreflightExceptionItem): Tier1OverrideInput {
  return {
    elementId: item.elementId,
    cadLayer: item.cadLayer,
    applyToLayer: true,
    category: item.suggestedCategory,
    family:
      item.suggestedFamily ||
      DEFAULT_FAMILY_BY_CATEGORY[item.suggestedCategory] ||
      DEFAULT_FAMILY_BY_CATEGORY.Walls,
    levelName: item.levelName,
    heightMm: item.defaultHeightMm,
    sillMm: item.defaultSillMm,
  };
}

export function useIgnoreLayersMutation() {
  const client = useQueryClient();
  return useMutation({
    mutationFn: async (layers: string[]) => {
      let syncedWithHost = false;
      try {
        await photinoBridge.invoke('preflight.ignoreLayers', layers, 120_000);
        syncedWithHost = true;
      } catch (error) {
        if (isNativeHost()) throw error;
      }
      return { layers, syncedWithHost };
    },
    onSuccess: async ({ layers, syncedWithHost }) => {
      const ignored = new Set(layers.map((x) => x.toLowerCase()));
      client.setQueryData<PreflightDiagnosticsSnapshot>(PREFLIGHT_QUERY_KEY, (previous) => {
        if (!previous) return previous;
        const items = previous.items.filter((item) => !ignored.has(item.cadLayer.toLowerCase()));
        return {
          ...previous,
          items,
          amberCount: items.filter(
            (item) => item.severity === 'amber' && item.suggestedCategory !== 'Ignore',
          ).length,
        };
      });
      await revalidateAfterOverride(client, syncedWithHost, layers);
    },
  });
}

export function useAcceptSuggestedMappingsMutation() {
  const client = useQueryClient();
  return useMutation({
    mutationFn: async (suggestedItems: readonly PreflightExceptionItem[]) => {
      const overrides = suggestedItems.map(buildSuggestedOverride);
      let syncedWithHost = false;
      if (overrides.length > 0) {
        try {
          await photinoBridge.invoke('preflight.applyOverrides', overrides, 120_000);
          syncedWithHost = true;
        } catch (error) {
          if (isNativeHost()) throw error;
        }
      }
      return { overrides, syncedWithHost };
    },
    onSuccess: async ({ overrides, syncedWithHost }) => {
      if (overrides.length === 0) return;
      const byLayer = new Map(overrides.map((o) => [o.cadLayer.toLowerCase(), o]));
      const affectedIds: string[] = [];

      client.setQueryData<PreflightDiagnosticsSnapshot>(PREFLIGHT_QUERY_KEY, (prev) => {
        if (!prev) return prev;
        const nextItems = prev.items.map((item) => {
          const override = byLayer.get(item.cadLayer.toLowerCase());
          if (!override) return item;
          affectedIds.push(item.elementId);
          return {
            ...item,
            severity: 'green' as const,
            reasonCode: 'READY' as const,
            suggestedCategory: override.category,
            suggestedFamily: override.family,
            levelName: override.levelName,
            defaultHeightMm: override.heightMm,
            defaultSillMm: override.sillMm,
            resolved: true,
          };
        });
        const amberCount = nextItems.filter(
          (i) => i.severity === 'amber' && i.suggestedCategory !== 'Ignore',
        ).length;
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
      if (affectedIds.length > 0) {
        viewport.setHighlights(Object.fromEntries(affectedIds.map((id) => [id, 'green' as const])));
      }
      const preflightStore = usePreflightStore.getState();
      for (const override of overrides) {
        preflightStore.recordOverride(override, [override.elementId]);
      }

      await revalidateAfterOverride(
        client,
        syncedWithHost,
        overrides.map((o) => o.cadLayer),
      );
    },
  });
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
      let syncedWithHost = false;
      try {
        await photinoBridge.invoke('preflight.applyOverride', input, 120_000);
        syncedWithHost = true;
      } catch (error) {
        if (isNativeHost()) throw error;
      }
      return { input, syncedWithHost };
    },
    onSuccess: async ({ input, syncedWithHost }) => {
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
        const amberCount = nextItems.filter(
          (i) => i.severity === 'amber' && i.suggestedCategory !== 'Ignore',
        ).length;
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
      viewport.setHighlights(Object.fromEntries(idsToHighlight.map((id) => [id, 'green' as const])));
      usePreflightStore.getState().recordOverride(input, idsToHighlight);
      await revalidateAfterOverride(
        queryClient,
        syncedWithHost,
        input.applyToLayer ? [input.cadLayer] : undefined,
      );
    },
  });
}

export function useApplyTier2SettingsMutation() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: async (settings: Tier2Settings) => {
      let syncedWithHost = false;
      try {
        await photinoBridge.invoke('preflight.updateTolerances', settings, 120_000);
        syncedWithHost = true;
      } catch (error) {
        if (isNativeHost()) throw error;
      }
      return { settings, syncedWithHost };
    },
    onSuccess: async ({ settings, syncedWithHost }) => {
      usePreflightStore.getState().updateTier2Settings(settings);
      await revalidateAfterOverride(queryClient, syncedWithHost);
    },
  });
}

export function useDuplicateWallTypeMutation() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: async (duplication: Tier3WallTypeDuplication) => {
      let syncedWithHost = false;
      try {
        await photinoBridge.invoke('preflight.duplicateWallType', duplication, 120_000);
        syncedWithHost = true;
      } catch (error) {
        if (isNativeHost()) throw error;
      }
      return { duplication, syncedWithHost };
    },
    onSuccess: async ({ duplication, syncedWithHost }) => {
      usePreflightStore.getState().recordWallTypeDuplication(duplication);
      await revalidateAfterOverride(queryClient, syncedWithHost);
    },
  });
}

export function useResetOverridesMutation() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: async () => {
      let syncedWithHost = false;
      try {
        await photinoBridge.invoke('preflight.resetOverrides', undefined, 120_000);
        syncedWithHost = true;
      } catch (error) {
        if (isNativeHost()) throw error;
      }
      const fresh = syncedWithHost
        ? await loadPreflightDiagnostics()
        : buildFallbackPreflightSnapshot();
      return { fresh, syncedWithHost };
    },
    onSuccess: async ({ fresh, syncedWithHost }) => {
      queryClient.setQueryData(PREFLIGHT_QUERY_KEY, fresh);
      const viewport = useViewportStore.getState();
      viewport.setHighlights(Object.fromEntries(fresh.items.map((item) => [item.elementId, item.severity])));
      usePreflightStore.getState().resetAll();
      await revalidateAfterOverride(queryClient, syncedWithHost);
    },
  });
}
