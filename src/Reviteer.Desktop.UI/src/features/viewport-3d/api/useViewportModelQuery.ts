import { useQuery } from '@tanstack/react-query';
import { photinoBridge } from '@/shared/bridge/photinoBridge';
import { previewFixture, type ViewportPreview } from '@/features/viewport-3d/api/previewFixture';

export async function loadViewportModel(): Promise<ViewportPreview> {
  try {
    const preview = await photinoBridge.invoke<ViewportPreview>('conversion.getPreview', undefined, 3000);
    if (preview?.rawCadGraph && preview.semanticModel) return preview;
  } catch { /* Older hosts and browser mode use the sample. */ }
  return previewFixture;
}
export function useViewportModelQuery() {
  return useQuery({ queryKey: ['viewport', 'preview'], queryFn: loadViewportModel, staleTime: Infinity });
}
