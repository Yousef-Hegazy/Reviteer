import { usePreflightStore } from '@/features/preflight-exceptions/store/usePreflightStore';
import { clearConversionPreview } from '@/features/project-import/api/previewSessionIpc';
import { useViewportStore } from '@/features/viewport-3d/store/useViewportStore';

export interface InputInvalidationEffects {
  /** Close the preflight drawer as well. */
  closeDrawer?: boolean;
  /** Output paths whose host-side preview session must be cleared; omit to leave the host untouched. */
  previewPaths?: readonly string[];
}

/**
 * Side effects of an input change (clear viewport preview, temporary mappings, host preview session).
 * Store actions call this AFTER `set()` so state updaters stay pure (FE-32).
 */
export function runInputInvalidationEffects({ closeDrawer = false, previewPaths }: InputInvalidationEffects): void {
  useViewportStore.getState().clearPreviewState();
  usePreflightStore.getState().clearTemporaryMappings();
  if (closeDrawer) {
    usePreflightStore.getState().setDrawerOpen(false);
  }
  if (previewPaths) {
    void clearConversionPreview([...previewPaths]);
  }
}
