import { useQuery } from '@tanstack/react-query';
import { isNativeHost, photinoBridge } from '@/shared/bridge/photinoBridge';
import { previewFixture, type ViewportPreview } from '@/features/viewport-3d/api/previewFixture';

export async function loadViewportModel(): Promise<ViewportPreview | null> {
  try {
    const preview = await photinoBridge.invoke<ViewportPreview>('conversion.getPreview', undefined, 3000);
    if (preview?.rawCadGraph && preview.semanticModel) return preview;
  } catch (error) {
    if (isNativeHost()) throw error;
  }
  return isNativeHost() ? null : previewFixture;
}
export function useViewportModelQuery() {
  return useQuery({ queryKey: ['viewport', 'preview'], queryFn: loadViewportModel, staleTime: Infinity });
}
