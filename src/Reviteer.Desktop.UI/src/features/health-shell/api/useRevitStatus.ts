import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { isNativeHost, photinoBridge } from '@/shared/bridge/photinoBridge';

export type RevitAvailabilityState =
  | 'connected'
  | 'revit_not_running'
  | 'addin_not_registered'
  | 'addin_assembly_missing'
  | 'revit_running_addin_unresponsive'
  | 'revit_not_installed';

export interface RevitAvailabilityStatus {
  readonly connected: boolean;
  readonly state?: RevitAvailabilityState;
  readonly revitRunning?: boolean;
  readonly addinRegistered?: boolean;
  readonly addinAssemblyPresent?: boolean;
  readonly installedVersions?: readonly string[];
  readonly preferredVersion?: string | null;
  readonly revitExecutablePath?: string | null;
  readonly addinManifestPath?: string | null;
}

export function useRevitStatus(refetchInterval = 15000) {
  return useQuery({
    queryKey: ['revit', 'status'],
    queryFn: async (): Promise<RevitAvailabilityStatus> =>
      isNativeHost()
        ? photinoBridge.invoke<RevitAvailabilityStatus>('revit.status', undefined, 2500)
        : { connected: false, state: 'revit_not_running' },
    refetchInterval,
    retry: false,
  });
}

export function useLaunchRevitMutation() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: () =>
      photinoBridge.invoke<{ launched: boolean; alreadyRunning: boolean; version?: string | null }>(
        'revit.launch',
        undefined,
        15000,
      ),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: ['revit', 'status'] });
    },
  });
}

export function useRegisterRevitAddinMutation() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: () =>
      photinoBridge.invoke<{ registered: boolean; message: string; manifestPath?: string | null }>(
        'revit.registerAddin',
        undefined,
        15000,
      ),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: ['revit', 'status'] });
    },
  });
}
