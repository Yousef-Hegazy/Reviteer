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
