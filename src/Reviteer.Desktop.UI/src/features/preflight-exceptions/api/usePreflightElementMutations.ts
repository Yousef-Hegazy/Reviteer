import { useMutation, useQueryClient } from '@tanstack/react-query';
import { deriveUnknownLayers } from '@/features/preflight-exceptions/api/preflightFixtures';
import { useViewportStore } from '@/features/viewport-3d/store/useViewportStore';
import { usePreflightStore } from '@/features/preflight-exceptions/store/usePreflightStore';
import type { PreflightDiagnosticsSnapshot, PreflightExceptionItem } from '@/features/preflight-exceptions/types';
import { photinoBridge } from '@/shared/bridge/photinoBridge';
import { PREFLIGHT_QUERY_KEY, captureValidationRevision, isSameValidationRevision, OverrideSyncResult, parseOverrideSyncResult, enqueuePreflightMutation, cancelPreviewAndDiagnosticsQueries, isBrowserFallbackError, updateRegionStatuses, revalidateAfterOverride, buildSuggestedOverride } from '@/features/preflight-exceptions/api/preflightMutationSupport';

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

