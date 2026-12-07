import { type QueryClient } from '@tanstack/react-query';
import { DEFAULT_FIRM_PROFILES } from '@/features/project-import/api/presets';
import { buildConversionRequest, getConversionInputKey, validateConversionInputs } from '@/features/project-import/api/projectImportIpc';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import type { ConversionStartRequest, FirmProfileOption } from '@/features/project-import/types';
import { DEFAULT_FAMILY_BY_CATEGORY } from '@/features/preflight-exceptions/api/preflightFixtures';
import type { PreflightExceptionItem, PreflightRegionSummary, Tier1OverrideInput } from '@/features/preflight-exceptions/types';
import { isNativeHost } from '@/shared/bridge/photinoBridge';
import { queryKeys } from '@/shared/query/queryClient';
import { useShellStore } from '@/shared/stores/useShellStore';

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

export function updateRegionStatuses(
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

export function buildSuggestedOverride(item: PreflightExceptionItem): Tier1OverrideInput {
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

