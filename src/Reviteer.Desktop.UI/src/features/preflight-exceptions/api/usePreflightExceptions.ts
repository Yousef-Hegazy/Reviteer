import { type QueryClient, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { DEFAULT_FIRM_PROFILES } from '@/features/project-import/api/presets';
import {
  buildConversionRequest,
  getConversionInputKey,
  validateConversionInputs,
} from '@/features/project-import/api/projectImportIpc';
import { useFirmProfilesQuery } from '@/features/project-import/api/useFirmProfilesQuery';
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

export function getPreflightQueryKey(inputKey: string | null, validationRevision: number) {
  if (!inputKey && validationRevision === 0) {
    return PREFLIGHT_QUERY_KEY;
  }
  return [...PREFLIGHT_QUERY_KEY, inputKey ?? 'empty', validationRevision] as const;
}

function captureValidationRevision(): number {
  return useProjectImportStore.getState().validationRevision;
}

function isSameValidationRevision(revision: number | undefined): boolean {
  return revision === undefined || useProjectImportStore.getState().validationRevision === revision;
}

function isBrowserFallbackError(error: unknown): boolean {
  if (isNativeHost() || !(error instanceof Error)) {
    return false;
  }
  return (
    error.message.includes('No browser mock registered for IPC method') ||
    error.message === 'browser fallback'
  );
}

function buildActiveValidationRequest(queryClient: QueryClient): ConversionStartRequest | null {
  const { files, selectedProfileId, outputPath } = useProjectImportStore.getState();
  const profiles =
    queryClient.getQueryData<readonly FirmProfileOption[]>(queryKeys.projectImport.profiles()) ??
    DEFAULT_FIRM_PROFILES;
  return buildConversionRequest(files, profiles, selectedProfileId, outputPath);
}

async function revalidateAfterOverride(
  queryClient: QueryClient,
  syncedWithHost: boolean,
  affectedLayers?: readonly string[],
  expectedRevision?: number,
): Promise<void> {
  if (!isSameValidationRevision(expectedRevision)) return;
  if (affectedLayers && affectedLayers.length > 0) {
    useProjectImportStore.getState().clearUnmappedWarnings(affectedLayers);
  }
  if (!syncedWithHost) return;

  const request = buildActiveValidationRequest(queryClient);
  const inputKey = getConversionInputKey(request);
  const revisionBefore = expectedRevision ?? captureValidationRevision();
  if (request && inputKey) {
    try {
      const outcome = await validateConversionInputs(request);
      if (isSameValidationRevision(revisionBefore)) {
        useProjectImportStore.getState().finishValidation(outcome, inputKey, revisionBefore);
      }
    } catch {
      // Backend override handlers already re-ran ValidateAsync on the active PreviewSession.
    }
  }
  if (!isSameValidationRevision(revisionBefore)) return;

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

export function useExcludeElementsMutation() {
  const client = useQueryClient();
  return useMutation({
    onMutate: () => ({ revision: captureValidationRevision() }),
    mutationFn: async (itemsToExclude: readonly PreflightExceptionItem[]) => {
      const overrides: Tier1OverrideInput[] = itemsToExclude.map((item) => ({
        elementId: item.elementId,
        cadLayer: item.cadLayer,
        applyToLayer: false,
        category: 'Ignore',
        family: 'Ignore',
        levelName: item.levelName,
        heightMm: item.defaultHeightMm,
        sillMm: item.defaultSillMm,
      }));
      let syncedWithHost = false;
      if (overrides.length > 0) {
        try {
          await photinoBridge.invoke('preflight.applyOverrides', overrides, 120_000);
          syncedWithHost = true;
        } catch (error) {
          if (!isBrowserFallbackError(error)) throw error;
        }
      }
      return { excludedIds: new Set(itemsToExclude.map((x) => x.elementId)), overrides, syncedWithHost };
    },
    onSuccess: async ({ excludedIds, overrides, syncedWithHost }, _vars, context) => {
      if (overrides.length === 0 || !isSameValidationRevision(context?.revision)) return;
      client.setQueriesData<PreflightDiagnosticsSnapshot>(
        { queryKey: PREFLIGHT_QUERY_KEY },
        (prev) => {
          if (!prev) return prev;
          const items = prev.items.filter((item) => !excludedIds.has(item.elementId));
          const readyCount = items.filter((i) => i.severity === 'green').length;
          const nonItemReady = Math.max(0, prev.readyCount - prev.items.filter((i) => i.severity === 'green').length);
          return {
            ...prev,
            readyCount: nonItemReady + readyCount,
            amberCount: items.filter((i) => i.severity === 'amber' && i.suggestedCategory !== 'Ignore').length,
            items,
            regions: prev.regions?.filter((r) => r.elementIds.some((id) => !excludedIds.has(id))),
          };
        },
      );
      await revalidateAfterOverride(client, syncedWithHost, undefined, context?.revision);
    },
  });
}

export function useIgnoreLayersMutation() {
  const client = useQueryClient();
  return useMutation({
    onMutate: () => ({ revision: captureValidationRevision() }),
    mutationFn: async (layers: string[]) => {
      let syncedWithHost = false;
      try {
        await photinoBridge.invoke('preflight.ignoreLayers', layers, 120_000);
        syncedWithHost = true;
      } catch (error) {
        if (!isBrowserFallbackError(error)) throw error;
      }
      return { layers, syncedWithHost };
    },
    onSuccess: async ({ layers, syncedWithHost }, _vars, context) => {
      if (!isSameValidationRevision(context?.revision)) return;
      const ignored = new Set(layers.map((x) => x.toLowerCase()));
      client.setQueriesData<PreflightDiagnosticsSnapshot>(
        { queryKey: PREFLIGHT_QUERY_KEY },
        (previous) => {
          if (!previous) return previous;
          const items = previous.items.filter((item) => !ignored.has(item.cadLayer.toLowerCase()));
          return {
            ...previous,
            items,
            amberCount: items.filter(
              (item) => item.severity === 'amber' && item.suggestedCategory !== 'Ignore',
            ).length,
          };
        },
      );
      await revalidateAfterOverride(client, syncedWithHost, layers, context?.revision);
    },
  });
}

export function useAcceptSuggestedMappingsMutation() {
  const client = useQueryClient();
  return useMutation({
    onMutate: () => ({ revision: captureValidationRevision() }),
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
    onSuccess: async ({ overrides, syncedWithHost }, _vars, context) => {
      if (overrides.length === 0 || !isSameValidationRevision(context?.revision)) return;
      const byLayer = new Map(overrides.map((o) => [o.cadLayer.toLowerCase(), o]));
      const affectedIds: string[] = [];

      client.setQueriesData<PreflightDiagnosticsSnapshot>(
        { queryKey: PREFLIGHT_QUERY_KEY },
        (prev) => {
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
        },
      );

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
        context?.revision,
      );
    },
  });
}

export async function loadPreflightDiagnostics(
  allowBrowserFixture = true,
): Promise<PreflightDiagnosticsSnapshot> {
  try {
    const snapshot = await photinoBridge.invoke<PreflightDiagnosticsSnapshot>(
      'preflight.getDiagnostics',
      undefined,
      30_000,
    );
    if (snapshot && Array.isArray(snapshot.items)) {
      return snapshot;
    }
    throw new Error('Diagnostics response was invalid.');
  } catch (error) {
    if (!isBrowserFallbackError(error)) {
      throw error;
    }
  }
  return allowBrowserFixture
    ? buildFallbackPreflightSnapshot()
    : { readyCount: 0, amberCount: 0, redCount: 0, items: [] };
}

export function usePreflightValidationState() {
  const files = useProjectImportStore((s) => s.files);
  const selectedProfileId = useProjectImportStore((s) => s.selectedProfileId);
  const outputPath = useProjectImportStore((s) => s.outputPath);
  const jobStatus = useProjectImportStore((s) => s.jobStatus);
  const validatedInputKey = useProjectImportStore((s) => s.validatedInputKey);
  const validationRevision = useProjectImportStore((s) => s.validationRevision);
  const importRevision = useProjectImportStore((s) => s.importRevision);
  const error = useProjectImportStore((s) => s.error);
  const { data: profiles = DEFAULT_FIRM_PROFILES } = useFirmProfilesQuery();

  const request = buildConversionRequest(files, profiles, selectedProfileId, outputPath);
  const inputKey = getConversionInputKey(request);
  const hasFiles = files.length > 0;
  const hasValidatedCurrentInputs =
    hasFiles &&
    inputKey !== null &&
    (validatedInputKey === inputKey ||
      error === 'NO_MAPPED_ELEMENTS' ||
      jobStatus === 'completed');
  const needsValidation = hasFiles && !hasValidatedCurrentInputs && jobStatus !== 'validating';

  return {
    request,
    inputKey,
    validationRevision,
    importRevision,
    hasFiles,
    hasValidatedCurrentInputs,
    needsValidation,
    canFetch: jobStatus !== 'validating' && (!hasFiles || hasValidatedCurrentInputs),
  };
}

export function usePreflightDiagnosticsQuery() {
  const { inputKey, validationRevision, canFetch } = usePreflightValidationState();

  return useQuery({
    queryKey: getPreflightQueryKey(inputKey, validationRevision),
    queryFn: () => {
      const { files, validationRevision: rev } = useProjectImportStore.getState();
      return loadPreflightDiagnostics(files.length === 0 && rev === 0);
    },
    enabled: canFetch,
    staleTime: Infinity,
  });
}

export function useApplyTier1OverrideMutation() {
  const queryClient = useQueryClient();
  return useMutation({
    onMutate: () => ({ revision: captureValidationRevision() }),
    mutationFn: async (input: Tier1OverrideInput) => {
      let syncedWithHost = false;
      try {
        await photinoBridge.invoke('preflight.applyOverride', input, 120_000);
        syncedWithHost = true;
      } catch (error) {
        if (!isBrowserFallbackError(error)) throw error;
      }
      return { input, syncedWithHost };
    },
    onSuccess: async ({ input, syncedWithHost }, _vars, context) => {
      if (!isSameValidationRevision(context?.revision)) return;
      const affectedIds: string[] = [];
      queryClient.setQueriesData<PreflightDiagnosticsSnapshot>(
        { queryKey: PREFLIGHT_QUERY_KEY },
        (prev) => {
          if (!prev) return prev;
          const isMatch = (item: PreflightExceptionItem) =>
            input.applyToLayer
              ? item.cadLayer.toLowerCase() === input.cadLayer.toLowerCase()
              : item.elementId === input.elementId;
          const nextItems =
            input.category === 'Ignore'
              ? prev.items.filter((item) => !isMatch(item))
              : prev.items.map((item) => {
                  if (!isMatch(item)) return item;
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
          const readyCount = nextItems.filter((i) => i.severity === 'green').length;
          const nonItemReady = Math.max(
            0,
            prev.readyCount - prev.items.filter((i) => i.severity === 'green').length,
          );
          return {
            ...prev,
            readyCount: nonItemReady + readyCount,
            amberCount,
            redCount,
            items: nextItems,
          };
        },
      );

      const viewport = useViewportStore.getState();
      const idsToHighlight = affectedIds.length > 0 ? affectedIds : [input.elementId];
      viewport.setHighlights(Object.fromEntries(idsToHighlight.map((id) => [id, 'green' as const])));
      usePreflightStore.getState().recordOverride(input, idsToHighlight);
      await revalidateAfterOverride(
        queryClient,
        syncedWithHost,
        input.applyToLayer ? [input.cadLayer] : undefined,
        context?.revision,
      );
    },
  });
}

export function useApplyTier2SettingsMutation() {
  const queryClient = useQueryClient();
  return useMutation({
    onMutate: () => ({ revision: captureValidationRevision() }),
    mutationFn: async (settings: Tier2Settings) => {
      let syncedWithHost = false;
      try {
        await photinoBridge.invoke('preflight.updateTolerances', settings, 120_000);
        syncedWithHost = true;
      } catch (error) {
        if (!isBrowserFallbackError(error)) throw error;
      }
      return { settings, syncedWithHost };
    },
    onSuccess: async ({ settings, syncedWithHost }, _vars, context) => {
      usePreflightStore.getState().updateTier2Settings(settings);
      await revalidateAfterOverride(queryClient, syncedWithHost, undefined, context?.revision);
    },
  });
}

export function useDuplicateWallTypeMutation() {
  const queryClient = useQueryClient();
  return useMutation({
    onMutate: () => ({ revision: captureValidationRevision() }),
    mutationFn: async (duplication: Tier3WallTypeDuplication) => {
      let syncedWithHost = false;
      try {
        await photinoBridge.invoke('preflight.duplicateWallType', duplication, 120_000);
        syncedWithHost = true;
      } catch (error) {
        if (!isBrowserFallbackError(error)) throw error;
      }
      return { duplication, syncedWithHost };
    },
    onSuccess: async ({ duplication, syncedWithHost }, _vars, context) => {
      usePreflightStore.getState().recordWallTypeDuplication(duplication);
      await revalidateAfterOverride(queryClient, syncedWithHost, undefined, context?.revision);
    },
  });
}

export function useResetOverridesMutation() {
  const queryClient = useQueryClient();
  return useMutation({
    onMutate: () => ({ revision: captureValidationRevision() }),
    mutationFn: async () => {
      let syncedWithHost = false;
      try {
        await photinoBridge.invoke('preflight.resetOverrides', undefined, 120_000);
        syncedWithHost = true;
      } catch (error) {
        if (!isBrowserFallbackError(error)) throw error;
      }
      return { syncedWithHost };
    },
    onSuccess: async ({ syncedWithHost }, _vars, context) => {
      if (!isSameValidationRevision(context?.revision)) return;
      usePreflightStore.getState().resetAll();
      if (!syncedWithHost) {
        const fresh = buildFallbackPreflightSnapshot();
        queryClient.setQueriesData({ queryKey: PREFLIGHT_QUERY_KEY }, fresh);
        useViewportStore
          .getState()
          .setHighlights(Object.fromEntries(fresh.items.map((item) => [item.elementId, item.severity])));
        return;
      }
      await revalidateAfterOverride(queryClient, true, undefined, context?.revision);
    },
  });
}
