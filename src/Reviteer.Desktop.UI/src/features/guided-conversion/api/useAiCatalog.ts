import { useQuery } from '@tanstack/react-query';
import { isNativeHost, photinoBridge } from '@/shared/bridge/photinoBridge';
import type { AiProviderCatalogResponse } from '@/shared/contracts/generated';

export function useAiCatalog() {
  return useQuery({
    queryKey: ['ai', 'providers', 'catalog'],
    queryFn: () => photinoBridge.invoke<AiProviderCatalogResponse>('ai.providers.catalog'),
    enabled: isNativeHost(),
  });
}
