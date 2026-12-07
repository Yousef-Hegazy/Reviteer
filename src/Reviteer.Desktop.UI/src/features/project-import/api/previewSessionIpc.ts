import { isNativeHost, photinoBridge } from '@/shared/bridge/photinoBridge';

let pendingClearPromise: Promise<void> = Promise.resolve();

function isBrowserFallbackError(error: unknown): boolean {
  if (isNativeHost() || !(error instanceof Error)) {
    return false;
  }
  return (
    error.message.includes('No browser mock registered for IPC method') ||
    error.message === 'browser fallback'
  );
}

/**
 * Invalidates the active backend preview and temporary Tier 1 overrides without
 * clearing persisted project (Tier 2) or firm profile (Tier 3) settings.
 */
export function clearConversionPreview(outputPaths: readonly string[] = []): Promise<void> {
  const uniquePaths = Array.from(new Set(outputPaths.filter(Boolean)));
  const run = pendingClearPromise.then(async () => {
    try {
      await photinoBridge.invoke('conversion.clearPreview', { outputPaths: uniquePaths }, 10_000);
    } catch (error) {
      if (isBrowserFallbackError(error) || !isNativeHost()) {
        return;
      }
      throw error;
    }
  });
  pendingClearPromise = run.catch(() => {});
  return run;
}

export function waitForPendingPreviewClear(): Promise<void> {
  return pendingClearPromise;
}

/**
 * Re-points the validated preview at a new build output without invalidating it. Resolves false when the host
 * has no active preview or rejects the path; callers then fall back to a full invalidation.
 */
export async function setPreviewOutputPath(outputPath: string): Promise<boolean> {
  await waitForPendingPreviewClear();
  try {
    return (await photinoBridge.invoke<boolean>('conversion.setOutputPath', { outputPath }, 10_000)) === true;
  } catch (error) {
    if (isBrowserFallbackError(error) || !isNativeHost()) return true;
    return false;
  }
}

export interface FreeOutputResolution {
  readonly outputPath: string;
  readonly renamed: boolean;
  readonly originalPath: string;
}

/** Simplified never asks about an existing output: the host returns the next free "Name (2).rvt" (GUIDE-06). */
export async function resolveFreeOutputPath(outputPath: string): Promise<FreeOutputResolution> {
  try {
    return await photinoBridge.invoke<FreeOutputResolution>('conversion.resolveFreeOutput', { outputPath }, 10_000);
  } catch (error) {
    if (isBrowserFallbackError(error) || !isNativeHost()) {
      return { outputPath, renamed: false, originalPath: outputPath };
    }
    throw error;
  }
}
