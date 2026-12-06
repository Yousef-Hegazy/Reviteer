import { useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { photinoBridge } from '@/shared/bridge/photinoBridge';
import type {
  EnvironmentHealthStatus,
  EnvironmentInstallSnapshot,
} from '@/shared/contracts/generated';

export function useEnvironmentHealth() {
  const queryClient = useQueryClient();
  const [started, setStarted] = useState(false);

  const health = useQuery({
    queryKey: ['environment-health'],
    queryFn: () => photinoBridge.invoke<EnvironmentHealthStatus>('environment.status'),
    retry: false,
  });

  const install = useMutation({
    mutationFn: () => photinoBridge.invoke('environment.install', { licenseAccepted: true }),
    onSuccess: () => {
      queryClient.removeQueries({ queryKey: ['environment-install'] });
      setStarted(true);
    },
  });

  const progress = useQuery({
    queryKey: ['environment-install', started],
    queryFn: () => photinoBridge.invoke<EnvironmentInstallSnapshot>('environment.poll'),
    enabled: started,
    refetchInterval: (query) => (query.state.data?.status === 'running' ? 1000 : false),
    retry: false,
  });

  const current = progress.data?.health ?? health.data;
  const running =
    install.isPending || (started && (!progress.data || progress.data.status === 'running'));
  const failed = install.isError || progress.isError || progress.data?.status === 'failed';

  const startInstall = () => {
    setStarted(false);
    install.mutate();
  };

  return {
    health,
    progress,
    current,
    running,
    failed,
    startInstall,
  };
}
