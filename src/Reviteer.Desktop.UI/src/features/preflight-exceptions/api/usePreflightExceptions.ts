import { CancelledError, type QueryClient, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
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
  deriveUnknownLayers,
} from '@/features/preflight-exceptions/api/preflightFixtures';
import { useViewportStore } from '@/features/viewport-3d/store/useViewportStore';
import { usePreflightStore } from '@/features/preflight-exceptions/store/usePreflightStore';
import type {
  PreflightDiagnosticsSnapshot,
  PreflightExceptionItem,
  PreflightRegionSummary,
  Tier1OverrideInput,
  Tier2Settings,
  Tier3WallTypeDuplication,
} from '@/features/preflight-exceptions/types';
import { isNativeHost, photinoBridge } from '@/shared/bridge/photinoBridge';
import { queryKeys } from '@/shared/query/queryClient';
import { useShellStore } from '@/shared/stores/useShellStore';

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

export function captureValidationRevision(): number {
  return useProjectImportStore.getState().validationRevision;
}

export function isSameValidationRevision(revision: number | undefined): boolean {
  return revision === undefined || useProjectImportStore.getState().validationRevision === revision;
}

export interface OverrideSyncResult {
  readonly ok?: boolean;
  readonly revision?: number;
  readonly fingerprint?: string;
  readonly warnings?: readonly string[];
}

export function parseOverrideSyncResult(value: unknown): OverrideSyncResult | null {
  if (value && typeof value === 'object' && 'revision' in value) {
    return value as OverrideSyncResult;
  }
  return null;
}

let pendingPreflightMutation: Promise<void> = Promise.resolve();

export function enqueuePreflightMutation<T>(
  expectedRevision: number | undefined,
  task: () => Promise<T>,
): Promise<T> {
  const run = pendingPreflightMutation.then(async () => {
    if (!isSameValidationRevision(expectedRevision)) {
      throw new Error('Validation inputs changed before override could be applied.');
    }
    return task();
  });
  pendingPreflightMutation = run.then(
    () => undefined,
    () => undefined,
  );
  return run;
}

export function cancelPreviewAndDiagnosticsQueries(queryClient: QueryClient): void {
  void queryClient.cancelQueries({ queryKey: PREFLIGHT_QUERY_KEY });
  void queryClient.cancelQueries({ queryKey: ['viewport', 'preview'] });
}

export function isBrowserFallbackError(error: unknown): boolean {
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
  const { arabicCadNormalization } = useShellStore.getState();
  const profiles =
    queryClient.getQueryData<readonly FirmProfileOption[]>(queryKeys.projectImport.profiles()) ??
    DEFAULT_FIRM_PROFILES;
  return buildConversionRequest(files, profiles, selectedProfileId, outputPath, arabicCadNormalization);
}

function updateRegionStatuses(
  regions: readonly PreflightRegionSummary[] | undefined,
  excludedIds: ReadonlySet<string>,
  restoredIds?: ReadonlySet<string>,
): { regions?: PreflightRegionSummary[]; selectedRegionId: string | null; excludedRegionCount: number } {
  if (!regions) {
    return { regions: undefined, selectedRegionId: null, excludedRegionCount: 0 };
  }
  const updated = regions.map((region) => {
    if (region.exclusionKind === 'role') {
      return {
        ...region,
        activeCount: 0,
        excludedCount: region.elementCount,
        status: 'excluded' as const,
      };
    }
    let activeCount = region.activeCount ?? region.elementIds.length;
    if (excludedIds.size > 0) {
      const newlyExcluded = region.elementIds.filter((id) => excludedIds.has(id)).length;
      activeCount = Math.max(0, activeCount - newlyExcluded);
    }
    if (restoredIds && restoredIds.size > 0) {
      const newlyRestored = region.elementIds.filter((id) => restoredIds.has(id)).length;
      activeCount = Math.min(region.elementCount, activeCount + newlyRestored);
    }
    const excludedCount = Math.max(0, region.elementCount - activeCount);
    const status: PreflightRegionSummary['status'] =
      activeCount === 0 ? 'excluded' : excludedCount === 0 ? 'active' : 'partial';
    const exclusionKind: PreflightRegionSummary['exclusionKind'] =
      excludedCount > 0 ? 'manual' : 'none';
    return { ...region, activeCount, excludedCount, status, exclusionKind };
  });
  const activeRegions = updated.filter((r) => (r.activeCount ?? 0) > 0);
  return {
    regions: updated,
    selectedRegionId: updated.length > 1 && activeRegions.length === 1 ? activeRegions[0].id : null,
    excludedRegionCount: updated.filter((r) => (r.activeCount ?? 0) === 0).length,
  };
}

export async function revalidateAfterOverride(
  queryClient: QueryClient,
  syncedWithHost: boolean,
  affectedLayers?: readonly string[],
  expectedRevision?: number,
  hostSyncResult?: OverrideSyncResult | null,
): Promise<void> {
  if (!isSameValidationRevision(expectedRevision)) return;
  if (affectedLayers && affectedLayers.length > 0) {
    useProjectImportStore.getState().clearUnmappedWarnings(affectedLayers);
  }
  if (!syncedWithHost) return;

  const revisionBefore = expectedRevision ?? captureValidationRevision();
  if (hostSyncResult && typeof hostSyncResult.revision === 'number') {
    useProjectImportStore
      .getState()
      .setHostPreviewRevision(
        hostSyncResult.revision,
        hostSyncResult.warnings,
        revisionBefore,
        hostSyncResult.fingerprint,
      );
  } else {
    const request = buildActiveValidationRequest(queryClient);
    const inputKey = getConversionInputKey(request);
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
    onMutate: () => {
      cancelPreviewAndDiagnosticsQueries(client);
      usePreflightStore.getState().beginScopeChange();
      return { revision: captureValidationRevision() };
    },
    mutationFn: async (input: readonly string[] | readonly PreflightExceptionItem[]) => {
      const expectedRevision = captureValidationRevision();
      const rawIds = input.map((entry) => (typeof entry === 'string' ? entry : entry.elementId));
      const uniqueIds = Array.from(new Set(rawIds.filter(Boolean)));
      let syncedWithHost = false;
      let hostSyncResult: OverrideSyncResult | null = null;
      if (uniqueIds.length > 0) {
        await enqueuePreflightMutation(expectedRevision, async () => {
          try {
            const reply = await photinoBridge.invoke<unknown>('preflight.excludeElements', uniqueIds, 120_000);
            syncedWithHost = true;
            hostSyncResult = parseOverrideSyncResult(reply);
          } catch (error) {
            if (!isBrowserFallbackError(error)) throw error;
          }
        });
      }
      return { excludedIds: new Set(uniqueIds), syncedWithHost, hostSyncResult };
    },
    onSuccess: async ({ excludedIds, syncedWithHost, hostSyncResult }, _vars, context) => {
      if (!isSameValidationRevision(context?.revision)) {
        usePreflightStore.getState().acknowledgeScopeChange();
        return;
      }
      if (excludedIds.size > 0) {
        const stashed: PreflightExceptionItem[] = [];
        client.setQueriesData<PreflightDiagnosticsSnapshot>(
          { queryKey: PREFLIGHT_QUERY_KEY },
          (prev) => {
            if (!prev) return prev;
            const removed = prev.items.filter((item) => excludedIds.has(item.elementId));
            stashed.push(...removed);
            const items = prev.items.filter((item) => !excludedIds.has(item.elementId));
            const regionState = updateRegionStatuses(prev.regions, excludedIds);
            const readyCount = prev.buildSummary ? prev.buildSummary.totalElements : prev.readyCount;
            return {
              ...prev,
              readyCount,
              amberCount: items.filter((i) => i.severity === 'amber' && i.suggestedCategory !== 'Ignore').length,
              excludedSummary: {
                elementCount: (prev.excludedSummary?.elementCount ?? 0) + removed.length,
                layers: prev.excludedSummary?.layers ?? [],
                regionCount: regionState.excludedRegionCount,
              },
              unknownLayers: deriveUnknownLayers(items),
              selectedRegionId: regionState.selectedRegionId,
              items,
              regions: regionState.regions,
            };
          },
        );
        if (stashed.length > 0) {
          usePreflightStore.getState().stashExcludedItems(stashed);
        }
        await revalidateAfterOverride(client, syncedWithHost, undefined, context?.revision, hostSyncResult);
      }
      usePreflightStore.getState().acknowledgeScopeChange();
    },
    onError: (error) => {
      usePreflightStore
        .getState()
        .failScopeChange(error instanceof Error ? error.message : 'Failed to update export scope.');
    },
  });
}

export function useRestoreElementsMutation() {
  const client = useQueryClient();
  return useMutation({
    onMutate: () => {
      cancelPreviewAndDiagnosticsQueries(client);
      usePreflightStore.getState().beginScopeChange();
      return { revision: captureValidationRevision() };
    },
    mutationFn: async (elementIds: readonly string[]) => {
      const expectedRevision = captureValidationRevision();
      const uniqueIds = Array.from(new Set(elementIds.filter(Boolean)));
      let syncedWithHost = false;
      let hostSyncResult: OverrideSyncResult | null = null;
      if (uniqueIds.length > 0) {
        await enqueuePreflightMutation(expectedRevision, async () => {
          try {
            const reply = await photinoBridge.invoke<unknown>('preflight.restoreElements', uniqueIds, 120_000);
            syncedWithHost = true;
            hostSyncResult = parseOverrideSyncResult(reply);
          } catch (error) {
            if (!isBrowserFallbackError(error)) throw error;
          }
        });
      }
      return { restoredIds: new Set(uniqueIds), syncedWithHost, hostSyncResult };
    },
    onSuccess: async ({ restoredIds, syncedWithHost, hostSyncResult }, _vars, context) => {
      if (!isSameValidationRevision(context?.revision)) {
        usePreflightStore.getState().acknowledgeScopeChange();
        return;
      }
      if (restoredIds.size > 0) {
        const preflightStore = usePreflightStore.getState();
        const recovered = preflightStore.popRestoredItems(restoredIds);
        const overrides = preflightStore.overridesByElementId;
        const recoveredWithMappings = recovered.map((item) => {
          const manual = overrides[item.elementId];
          if (!manual || manual.category === 'Ignore') return item;
          return {
            ...item,
            severity: 'green' as const,
            reasonCode: 'READY' as const,
            suggestedCategory: manual.category,
            suggestedFamily: manual.family,
            levelName: manual.levelName,
            defaultHeightMm: manual.heightMm,
            defaultSillMm: manual.sillMm,
            resolved: true,
          };
        });

        client.setQueriesData<PreflightDiagnosticsSnapshot>(
          { queryKey: PREFLIGHT_QUERY_KEY },
          (prev) => {
            if (!prev) return prev;
            const regionState = updateRegionStatuses(prev.regions, new Set(), restoredIds);
            const existingIds = new Set(prev.items.map((item) => item.elementId));
            const mergedItems = [
              ...prev.items,
              ...recoveredWithMappings.filter((item) => !existingIds.has(item.elementId)),
            ];
            return {
              ...prev,
              amberCount: mergedItems.filter(
                (i) => i.severity === 'amber' && i.suggestedCategory !== 'Ignore',
              ).length,
              unknownLayers: deriveUnknownLayers(mergedItems),
              selectedRegionId: regionState.selectedRegionId,
              items: mergedItems,
              regions: regionState.regions,
              excludedSummary: {
                elementCount: Math.max(0, (prev.excludedSummary?.elementCount ?? 0) - restoredIds.size),
                layers: prev.excludedSummary?.layers ?? [],
                regionCount: regionState.excludedRegionCount,
              },
            };
          },
        );
        await revalidateAfterOverride(client, syncedWithHost, undefined, context?.revision, hostSyncResult);
      }
      usePreflightStore.getState().acknowledgeScopeChange();
    },
    onError: (error) => {
      usePreflightStore
        .getState()
        .failScopeChange(error instanceof Error ? error.message : 'Failed to restore region elements.');
    },
  });
}

export function useIgnoreLayersMutation() {
  const client = useQueryClient();
  return useMutation({
    onMutate: () => {
      cancelPreviewAndDiagnosticsQueries(client);
      usePreflightStore.getState().beginScopeChange();
      return { revision: captureValidationRevision() };
    },
    mutationFn: async (layers: string[]) => {
      const expectedRevision = captureValidationRevision();
      let syncedWithHost = false;
      let hostSyncResult: OverrideSyncResult | null = null;
      await enqueuePreflightMutation(expectedRevision, async () => {
        try {
          const reply = await photinoBridge.invoke<unknown>('preflight.ignoreLayers', layers, 120_000);
          syncedWithHost = true;
          hostSyncResult = parseOverrideSyncResult(reply);
        } catch (error) {
          if (!isBrowserFallbackError(error)) throw error;
        }
      });
      return { layers, syncedWithHost, hostSyncResult };
    },
    onSuccess: async ({ layers, syncedWithHost, hostSyncResult }, _vars, context) => {
      if (!isSameValidationRevision(context?.revision)) {
        usePreflightStore.getState().acknowledgeScopeChange();
        return;
      }
      const ignored = new Set(layers.map((x) => x.toLowerCase()));
      client.setQueriesData<PreflightDiagnosticsSnapshot>(
        { queryKey: PREFLIGHT_QUERY_KEY },
        (previous) => {
          if (!previous) return previous;
          const removedCount = previous.items.filter((item) => ignored.has(item.cadLayer.toLowerCase())).length;
          const items = previous.items.filter((item) => !ignored.has(item.cadLayer.toLowerCase()));
          const mergedLayers = Array.from(new Set([...(previous.excludedSummary?.layers ?? []), ...layers])).sort();
          return {
            ...previous,
            items,
            amberCount: items.filter(
              (item) => item.severity === 'amber' && item.suggestedCategory !== 'Ignore',
            ).length,
            excludedSummary: {
              elementCount: (previous.excludedSummary?.elementCount ?? 0) + removedCount,
              layers: mergedLayers,
              regionCount: previous.excludedSummary?.regionCount ?? 0,
            },
            unknownLayers: deriveUnknownLayers(items),
          };
        },
      );
      await revalidateAfterOverride(client, syncedWithHost, layers, context?.revision, hostSyncResult);
      usePreflightStore.getState().acknowledgeScopeChange();
    },
    onError: (error) => {
      usePreflightStore
        .getState()
        .failScopeChange(error instanceof Error ? error.message : 'Failed to ignore layers.');
    },
  });
}

export function useAcceptSuggestedMappingsMutation() {
  const client = useQueryClient();
  return useMutation({
    onMutate: () => {
      cancelPreviewAndDiagnosticsQueries(client);
      return { revision: captureValidationRevision() };
    },
    mutationFn: async (suggestedItems: readonly PreflightExceptionItem[]) => {
      const expectedRevision = captureValidationRevision();
      const overrides = suggestedItems.map(buildSuggestedOverride);
      let syncedWithHost = false;
      let hostSyncResult: OverrideSyncResult | null = null;
      if (overrides.length > 0) {
        await enqueuePreflightMutation(expectedRevision, async () => {
          try {
            const reply = await photinoBridge.invoke<unknown>('preflight.applyOverrides', overrides, 120_000);
            syncedWithHost = true;
            hostSyncResult = parseOverrideSyncResult(reply);
          } catch (error) {
            if (!isBrowserFallbackError(error)) throw error;
          }
        });
      }
      return { overrides, syncedWithHost, hostSyncResult };
    },
    onSuccess: async ({ overrides, syncedWithHost, hostSyncResult }, _vars, context) => {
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
          const readyCount = prev.buildSummary
            ? prev.buildSummary.totalElements
            : Math.max(prev.readyCount, nextItems.filter((i) => i.severity === 'green').length);
          return {
            ...prev,
            readyCount,
            amberCount,
            redCount,
            unknownLayers: deriveUnknownLayers(nextItems),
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
        hostSyncResult,
      );
    },
  });
}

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
