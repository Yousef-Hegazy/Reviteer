import { useMutation, useQueryClient } from '@tanstack/react-query';
import {
  cancelPreviewAndDiagnosticsQueries,
  captureValidationRevision,
  enqueuePreflightMutation,
  isBrowserFallbackError,
  isSameValidationRevision,
  parseOverrideSyncResult,
  PREFLIGHT_QUERY_KEY,
  revalidateAfterOverride,
  type OverrideSyncResult,
} from '@/features/preflight-exceptions/api/usePreflightExceptions';
import { usePreflightStore } from '@/features/preflight-exceptions/store/usePreflightStore';
import type {
  PreflightDiagnosticsSnapshot,
  ResetTextDispositionInput,
  SetTextDispositionInput,
} from '@/features/preflight-exceptions/types';
import { photinoBridge } from '@/shared/bridge/photinoBridge';

export function useSetTextDispositionMutation() {
  const client = useQueryClient();
  return useMutation({
    onMutate: () => {
      cancelPreviewAndDiagnosticsQueries(client);
      usePreflightStore.getState().beginScopeChange();
      return { revision: captureValidationRevision() };
    },
    mutationFn: async (input: SetTextDispositionInput) => {
      const expectedRevision = captureValidationRevision();
      let syncedWithHost = false;
      let hostSyncResult: OverrideSyncResult | null = null;
      await enqueuePreflightMutation(expectedRevision, async () => {
        try {
          const reply = await photinoBridge.invoke<unknown>('preflight.setTextDisposition', input, 120_000);
          syncedWithHost = true;
          hostSyncResult = parseOverrideSyncResult(reply);
        } catch (error) {
          if (!isBrowserFallbackError(error)) throw error;
        }
      });
      return { input, syncedWithHost, hostSyncResult };
    },
    onSuccess: async ({ input, syncedWithHost, hostSyncResult }, _vars, context) => {
      if (!isSameValidationRevision(context?.revision)) {
        usePreflightStore.getState().acknowledgeScopeChange();
        return;
      }

      client.setQueriesData<PreflightDiagnosticsSnapshot>(
        { queryKey: PREFLIGHT_QUERY_KEY },
        (prev) => {
          if (!prev?.textItems) return prev;
          const nextTextItems = prev.textItems.map((item) => {
            const matches = input.applyToLayer
              ? item.cadLayer.toLowerCase() === input.cadLayer.toLowerCase()
              : item.id === input.elementId;
            if (!matches) return item;
            return {
              ...item,
              disposition: input.disposition,
              roomRole: input.roomRole ?? item.roomRole,
              hasEntityOverride: input.applyToLayer ? item.hasEntityOverride : true,
            };
          });
          const textNotes = nextTextItems.filter(
            (t) => t.disposition === 'ExportTextNote' && t.text.trim().length > 0,
          ).length;
          return {
            ...prev,
            textItems: nextTextItems,
            buildSummary: prev.buildSummary ? { ...prev.buildSummary, textNotes } : prev.buildSummary,
          };
        },
      );

      await revalidateAfterOverride(
        client,
        syncedWithHost,
        input.applyToLayer ? [input.cadLayer] : undefined,
        context?.revision,
        hostSyncResult,
      );
      usePreflightStore.getState().acknowledgeScopeChange();
    },
    onError: (error) => {
      usePreflightStore
        .getState()
        .failScopeChange(error instanceof Error ? error.message : 'Failed to update text disposition.');
    },
  });
}

export function useResetTextDispositionMutation() {
  const client = useQueryClient();
  return useMutation({
    onMutate: () => {
      cancelPreviewAndDiagnosticsQueries(client);
      usePreflightStore.getState().beginScopeChange();
      return { revision: captureValidationRevision() };
    },
    mutationFn: async (input: ResetTextDispositionInput) => {
      const expectedRevision = captureValidationRevision();
      let syncedWithHost = false;
      let hostSyncResult: OverrideSyncResult | null = null;
      await enqueuePreflightMutation(expectedRevision, async () => {
        try {
          const reply = await photinoBridge.invoke<unknown>('preflight.resetTextDisposition', input, 120_000);
          syncedWithHost = true;
          hostSyncResult = parseOverrideSyncResult(reply);
        } catch (error) {
          if (!isBrowserFallbackError(error)) throw error;
        }
      });
      return { input, syncedWithHost, hostSyncResult };
    },
    onSuccess: async ({ input, syncedWithHost, hostSyncResult }, _vars, context) => {
      if (!isSameValidationRevision(context?.revision)) {
        usePreflightStore.getState().acknowledgeScopeChange();
        return;
      }
      client.setQueriesData<PreflightDiagnosticsSnapshot>(
        { queryKey: PREFLIGHT_QUERY_KEY },
        (prev) => {
          if (!prev?.textItems) return prev;
          return {
            ...prev,
            textItems: prev.textItems.map((item) =>
              (input.applyToLayer
                ? item.cadLayer.toLowerCase() === input.cadLayer.toLowerCase()
                : item.id === input.elementId)
                ? { ...item, disposition: 'ReferenceOnly', hasEntityOverride: false }
                : item,
            ),
          };
        },
      );
      await revalidateAfterOverride(client, syncedWithHost, undefined, context?.revision, hostSyncResult);
      usePreflightStore.getState().acknowledgeScopeChange();
    },
    onError: (error) => {
      usePreflightStore
        .getState()
        .failScopeChange(error instanceof Error ? error.message : 'Failed to reset text disposition.');
    },
  });
}
