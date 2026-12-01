import { CancelledError, useQuery } from '@tanstack/react-query';
import { usePreflightValidationState } from '@/features/preflight-exceptions/api/usePreflightExceptions';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import { isNativeHost, photinoBridge } from '@/shared/bridge/photinoBridge';
import { previewFixture, type ViewportPreview } from '@/features/viewport-3d/api/previewFixture';

export const VIEWPORT_PREVIEW_QUERY_KEY = ['viewport', 'preview'] as const;

export function getViewportPreviewQueryKey(
  inputKey: string | null,
  validationRevision: number,
) {
  if (!inputKey && validationRevision === 0) {
    return VIEWPORT_PREVIEW_QUERY_KEY;
  }
  return [...VIEWPORT_PREVIEW_QUERY_KEY, inputKey ?? 'empty', validationRevision] as const;
}

export async function loadViewportModel(allowBrowserFixture = true): Promise<ViewportPreview | null> {
  try {
    const preview = await photinoBridge.invoke<ViewportPreview>('conversion.getPreview', undefined, 3000);
    if (preview?.rawCadGraph && preview.semanticModel) return preview;
  } catch (error) {
    if (isNativeHost()) throw error;
  }
  return isNativeHost() || !allowBrowserFixture ? null : previewFixture;
}

export function useViewportModelQuery() {
  const { inputKey, validationRevision, canFetch } = usePreflightValidationState();
  return useQuery({
    queryKey: getViewportPreviewQueryKey(inputKey, validationRevision),
    queryFn: async ({ signal }) => {
      const { files, validationRevision: rev } = useProjectImportStore.getState();
      const preview = await loadViewportModel(files.length === 0 && rev === 0);
      if (signal?.aborted || useProjectImportStore.getState().validationRevision !== rev) {
        throw new CancelledError();
      }
      return preview;
    },
    enabled: canFetch,
    staleTime: Infinity,
  });
}
