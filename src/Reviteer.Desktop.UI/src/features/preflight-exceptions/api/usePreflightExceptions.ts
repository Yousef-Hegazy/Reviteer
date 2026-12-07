import { CancelledError, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { DEFAULT_FIRM_PROFILES } from '@/features/project-import/api/presets';
import { buildConversionRequest, getConversionInputKey } from '@/features/project-import/api/projectImportIpc';
import { useFirmProfilesQuery } from '@/features/project-import/api/useFirmProfilesQuery';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import { BUILDING_SUGGESTION_CATEGORIES, buildFallbackPreflightSnapshot, DEFAULT_FAMILY_BY_CATEGORY, DEFAULT_PREFLIGHT_ITEMS, deriveUnknownLayers } from '@/features/preflight-exceptions/api/preflightFixtures';
import { useViewportStore } from '@/features/viewport-3d/store/useViewportStore';
import { usePreflightStore } from '@/features/preflight-exceptions/store/usePreflightStore';
import type { PreflightDiagnosticsSnapshot, PreflightExceptionItem, Tier1OverrideInput, Tier2Settings, Tier3WallTypeDuplication } from '@/features/preflight-exceptions/types';
import { photinoBridge } from '@/shared/bridge/photinoBridge';
import { useShellStore } from '@/shared/stores/useShellStore';
import { PREFLIGHT_QUERY_KEY, getPreflightQueryKey, captureValidationRevision, isSameValidationRevision, OverrideSyncResult, parseOverrideSyncResult, enqueuePreflightMutation, cancelPreviewAndDiagnosticsQueries, isBrowserFallbackError, revalidateAfterOverride } from '@/features/preflight-exceptions/api/preflightMutationSupport';


export {
  BUILDING_SUGGESTION_CATEGORIES,
  buildFallbackPreflightSnapshot,
  DEFAULT_FAMILY_BY_CATEGORY,
  DEFAULT_PREFLIGHT_ITEMS,
};


export * from '@/features/preflight-exceptions/api/preflightMutationSupport';
export * from '@/features/preflight-exceptions/api/usePreflightElementMutations';

export async function loadPreflightDiagnostics(
  allowBrowserFixture = true,
  signal?: AbortSignal,
): Promise<PreflightDiagnosticsSnapshot> {
  if (signal?.aborted) {
    throw new CancelledError();
  }
  try {
    const snapshot = await photinoBridge.invoke<PreflightDiagnosticsSnapshot>(
      'preflight.getDiagnostics',
      undefined,
      30_000,
      signal,
    );
    if (signal?.aborted) {
      throw new CancelledError();
    }
    if (snapshot && Array.isArray(snapshot.items)) {
      return snapshot;
    }
    throw new Error('Diagnostics response was invalid.');
  } catch (error) {
    if (error instanceof CancelledError || (error instanceof Error && error.name === 'AbortError')) {
      throw new CancelledError();
    }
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
  const templateOverride = useProjectImportStore((s) => s.templateOverride);
  const outputPath = useProjectImportStore((s) => s.outputPath);
  const jobStatus = useProjectImportStore((s) => s.jobStatus);
  const validatedInputKey = useProjectImportStore((s) => s.validatedInputKey);
  const validationRevision = useProjectImportStore((s) => s.validationRevision);
  const importRevision = useProjectImportStore((s) => s.importRevision);
  const error = useProjectImportStore((s) => s.error);
  const arabicCadNormalization = useShellStore((s) => s.arabicCadNormalization);
  const { data: profiles = DEFAULT_FIRM_PROFILES } = useFirmProfilesQuery();

  const baseRequest = buildConversionRequest(
    files,
    profiles,
    selectedProfileId,
    outputPath,
    arabicCadNormalization,
  );
  const request = baseRequest && templateOverride ? { ...baseRequest, templatePath: templateOverride } : baseRequest;
  const inputKey = getConversionInputKey(request);
  const hasFiles = files.length > 0;
  const hasValidatedCurrentInputs =
    hasFiles &&
    inputKey !== null &&
    (validatedInputKey === inputKey ||
      error === 'NO_MAPPED_ELEMENTS' ||
      jobStatus === 'completed');
  const needsValidation = hasFiles && !hasValidatedCurrentInputs && jobStatus !== 'validating';
  const allowInitialPreview =
    !hasFiles && validationRevision === 0 && importRevision === 0;

  return {
    request,
    inputKey,
    validationRevision,
    importRevision,
    hasFiles,
    hasValidatedCurrentInputs,
    needsValidation,
    canFetch: jobStatus !== 'validating' && (allowInitialPreview || hasValidatedCurrentInputs),
  };
}

export function usePreflightDiagnosticsQuery() {
  const { inputKey, validationRevision, canFetch } = usePreflightValidationState();

  return useQuery({
    queryKey: getPreflightQueryKey(inputKey, validationRevision),
    queryFn: async ({ signal }) => {
      const { files, validationRevision: rev, importRevision: impRev } =
        useProjectImportStore.getState();
      const snapshot = await loadPreflightDiagnostics(
        files.length === 0 && rev === 0 && impRev === 0,
        signal,
      );
      const latest = useProjectImportStore.getState();
      if (
        signal?.aborted ||
        latest.validationRevision !== rev ||
        latest.importRevision !== impRev
      ) {
        throw new CancelledError();
      }
      return snapshot;
    },
    enabled: canFetch,
    staleTime: Infinity,
  });
}

export function useApplyTier1OverrideMutation() {
  const queryClient = useQueryClient();
  return useMutation({
    onMutate: () => {
      cancelPreviewAndDiagnosticsQueries(queryClient);
      return { revision: captureValidationRevision() };
    },
    mutationFn: async (input: Tier1OverrideInput) => {
      const expectedRevision = captureValidationRevision();
      let syncedWithHost = false;
      let hostSyncResult: OverrideSyncResult | null = null;
      await enqueuePreflightMutation(expectedRevision, async () => {
        try {
          const reply = await photinoBridge.invoke<unknown>('preflight.applyOverride', input, 120_000);
          syncedWithHost = true;
          hostSyncResult = parseOverrideSyncResult(reply);
        } catch (error) {
          if (!isBrowserFallbackError(error)) throw error;
        }
      });
      return { input, syncedWithHost, hostSyncResult };
    },
    onSuccess: async ({ input, syncedWithHost, hostSyncResult }, _vars, context) => {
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
          const readyCount = prev.buildSummary
            ? prev.buildSummary.totalElements
            : Math.max(prev.readyCount, nextItems.filter((i) => i.severity === 'green').length);
          const removedCount = prev.items.length - nextItems.length;
          return {
            ...prev,
            readyCount,
            amberCount,
            redCount,
            excludedSummary:
              input.category === 'Ignore'
                ? {
                    elementCount: (prev.excludedSummary?.elementCount ?? 0) + removedCount,
                    layers: input.applyToLayer
                      ? Array.from(new Set([...(prev.excludedSummary?.layers ?? []), input.cadLayer])).sort()
                      : (prev.excludedSummary?.layers ?? []),
                    regionCount: prev.excludedSummary?.regionCount ?? 0,
                  }
                : prev.excludedSummary,
            unknownLayers: deriveUnknownLayers(nextItems),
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
        hostSyncResult,
      );
    },
  });
}

export function useApplyTier2SettingsMutation() {
  const queryClient = useQueryClient();
  return useMutation({
    onMutate: () => {
      cancelPreviewAndDiagnosticsQueries(queryClient);
      return { revision: captureValidationRevision() };
    },
    mutationFn: async (settings: Tier2Settings) => {
      const expectedRevision = captureValidationRevision();
      let syncedWithHost = false;
      let hostSyncResult: OverrideSyncResult | null = null;
      await enqueuePreflightMutation(expectedRevision, async () => {
        try {
          const reply = await photinoBridge.invoke<unknown>('preflight.updateTolerances', settings, 120_000);
          syncedWithHost = true;
          hostSyncResult = parseOverrideSyncResult(reply);
        } catch (error) {
          if (!isBrowserFallbackError(error)) throw error;
        }
      });
      return { settings, syncedWithHost, hostSyncResult };
    },
    onSuccess: async ({ settings, syncedWithHost, hostSyncResult }, _vars, context) => {
      if (!isSameValidationRevision(context?.revision)) return;
      usePreflightStore.getState().updateTier2Settings(settings);
      await revalidateAfterOverride(queryClient, syncedWithHost, undefined, context?.revision, hostSyncResult);
    },
  });
}

export function useDuplicateWallTypeMutation() {
  const queryClient = useQueryClient();
  return useMutation({
    onMutate: () => {
      cancelPreviewAndDiagnosticsQueries(queryClient);
      return { revision: captureValidationRevision() };
    },
    mutationFn: async (duplication: Tier3WallTypeDuplication) => {
      const expectedRevision = captureValidationRevision();
      let syncedWithHost = false;
      let hostSyncResult: OverrideSyncResult | null = null;
      await enqueuePreflightMutation(expectedRevision, async () => {
        try {
          const reply = await photinoBridge.invoke<unknown>('preflight.duplicateWallType', duplication, 120_000);
          syncedWithHost = true;
          hostSyncResult = parseOverrideSyncResult(reply);
        } catch (error) {
          if (!isBrowserFallbackError(error)) throw error;
        }
      });
      return { duplication, syncedWithHost, hostSyncResult };
    },
    onSuccess: async ({ duplication, syncedWithHost, hostSyncResult }, _vars, context) => {
      if (!isSameValidationRevision(context?.revision)) return;
      usePreflightStore.getState().recordWallTypeDuplication(duplication);
      await revalidateAfterOverride(queryClient, syncedWithHost, undefined, context?.revision, hostSyncResult);
    },
  });
}

export function useResetOverridesMutation() {
  const queryClient = useQueryClient();
  return useMutation({
    onMutate: () => {
      cancelPreviewAndDiagnosticsQueries(queryClient);
      usePreflightStore.getState().beginScopeChange();
      return { revision: captureValidationRevision() };
    },
    mutationFn: async () => {
      const expectedRevision = captureValidationRevision();
      let syncedWithHost = false;
      let hostSyncResult: OverrideSyncResult | null = null;
      await enqueuePreflightMutation(expectedRevision, async () => {
        try {
          const reply = await photinoBridge.invoke<unknown>('preflight.resetOverrides', undefined, 120_000);
          syncedWithHost = true;
          hostSyncResult = parseOverrideSyncResult(reply);
        } catch (error) {
          if (!isBrowserFallbackError(error)) throw error;
        }
      });
      return { syncedWithHost, hostSyncResult };
    },
    onSuccess: async ({ syncedWithHost, hostSyncResult }, _vars, context) => {
      if (!isSameValidationRevision(context?.revision)) {
        usePreflightStore.getState().acknowledgeScopeChange();
        return;
      }
      usePreflightStore.getState().resetAll();
      if (!syncedWithHost) {
        const fresh = buildFallbackPreflightSnapshot();
        queryClient.setQueriesData({ queryKey: PREFLIGHT_QUERY_KEY }, fresh);
        useViewportStore
          .getState()
          .replaceHighlights(Object.fromEntries(fresh.items.map((item) => [item.elementId, item.severity])));
        return;
      }
      usePreflightStore.getState().beginScopeChange();
      await revalidateAfterOverride(queryClient, true, undefined, context?.revision, hostSyncResult);
      usePreflightStore.getState().acknowledgeScopeChange();
    },
    onError: (error) => {
      usePreflightStore
        .getState()
        .failScopeChange(error instanceof Error ? error.message : 'Failed to reset overrides.');
    },
  });
}

