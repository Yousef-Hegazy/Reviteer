import { useQuery } from '@tanstack/react-query';
import { photinoBridge } from '../../../shared/bridge/photinoBridge';
import type { PongResponse } from '../../../shared/contracts/generated';
import { queryKeys } from '../../../shared/query/queryClient';

export function usePingQuery() {
  return useQuery({
    queryKey: queryKeys.health.ping(),
    queryFn: () =>
      photinoBridge.invoke<PongResponse>('ping', {
        clientTimestamp: new Date().toISOString(),
      }),
  });
}
