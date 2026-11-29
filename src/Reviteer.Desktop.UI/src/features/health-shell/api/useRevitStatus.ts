import { useQuery } from '@tanstack/react-query';
import { isNativeHost, photinoBridge } from '@/shared/bridge/photinoBridge';

export function useRevitStatus() {
  return useQuery({
    queryKey: ['revit', 'status'],
    queryFn: async () => isNativeHost() ? photinoBridge.invoke<{connected: boolean}>('revit.status', undefined, 2000) : {connected: false},
    refetchInterval: 15000,
    retry: false,
  });
}
