import { useQuery } from '@tanstack/react-query';
import { photinoBridge } from '@/shared/bridge/photinoBridge';

interface AiTraceStatus {
  enabled: boolean;
}

export function useAiTraceStatus() {
  return useQuery({
    queryKey: ['diagnostics', 'ai-trace-status'],
    queryFn: () => photinoBridge.invoke<AiTraceStatus>('diagnostics.aiTraceStatus'),
    retry: false,
  });
}
