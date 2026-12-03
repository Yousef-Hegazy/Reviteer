import { QueryClient } from '@tanstack/react-query';

export const queryKeys = {
  health: {
    all: ['health'] as const,
    ping: () => [...queryKeys.health.all, 'ping'] as const,
  },
  projectImport: {
    all: ['project-import'] as const,
    profiles: () => [...queryKeys.projectImport.all, 'profiles'] as const,
    poll: (jobId: string | null) => [...queryKeys.projectImport.all, 'poll', jobId] as const,
  },
  standards: {
    all: ['standards'] as const,
    profiles: () => [...queryKeys.standards.all, 'profiles'] as const,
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
