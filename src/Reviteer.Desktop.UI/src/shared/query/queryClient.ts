import { QueryClient } from '@tanstack/react-query';

export const queryKeys = {
  health: {
    all: ['health'] as const,
    ping: () => [...queryKeys.health.all, 'ping'] as const,
  },
};

export function createQueryClient(): QueryClient {
  return new QueryClient({
    defaultOptions: {
      queries: {
        staleTime: 30_000,
        retry: false,
        refetchOnWindowFocus: false,
      },
      mutations: {
        retry: false,
      },
    },
  });
}

export const queryClient = createQueryClient();
