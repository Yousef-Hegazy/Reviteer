import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { create } from 'zustand';
import { photinoBridge } from '@/shared/bridge/photinoBridge';
import type { AccountSessionStatus, AccountSignInRequest } from '@/shared/contracts/generated';

export const ACCOUNT_STATUS_QUERY_KEY = ['account', 'status'] as const;

/** The gateway can need a minute to wake (cold serverless DB); a 10 s default made first sign-in fail. */
export const ACCOUNT_IPC_TIMEOUT_MS = 75_000;

interface AccountSheetState {
  open: boolean;
  returnToSend: boolean;
  resumeSend: boolean;
  setOpen: (open: boolean) => void;
  openFromSend: () => void;
  finishFromSend: () => void;
  clearResumeSend: () => void;
}

export const useAccountSheetStore = create<AccountSheetState>((set) => ({
  open: false,
  returnToSend: false,
  resumeSend: false,
  setOpen: (open) => set((state) => ({ open, returnToSend: open ? state.returnToSend : false })),
  openFromSend: () => set({ open: true, returnToSend: true, resumeSend: false }),
  finishFromSend: () => set({ open: false, returnToSend: false, resumeSend: true }),
  clearResumeSend: () => set({ resumeSend: false }),
}));

export function useAccountSession() {
  const queryClient = useQueryClient();

  const statusQuery = useQuery({
    queryKey: ACCOUNT_STATUS_QUERY_KEY,
    queryFn: async () =>
      (await photinoBridge.invoke<AccountSessionStatus | undefined>('auth.status', undefined, ACCOUNT_IPC_TIMEOUT_MS)) ?? null,
    staleTime: 30_000,
    retry: false,
  });

  const signInMutation = useMutation({
    mutationFn: (request: AccountSignInRequest) =>
      photinoBridge.invoke<AccountSessionStatus>('auth.signIn', request, ACCOUNT_IPC_TIMEOUT_MS),
    onSuccess: (data) => {
      queryClient.setQueryData(ACCOUNT_STATUS_QUERY_KEY, data);
      void queryClient.invalidateQueries({ queryKey: ['ai', 'providers', 'catalog'] });
    },
  });

  const signOutMutation = useMutation({
    mutationFn: () => photinoBridge.invoke<AccountSessionStatus>('auth.signOut'),
    onSuccess: (data) => {
      queryClient.setQueryData(ACCOUNT_STATUS_QUERY_KEY, data);
      void queryClient.invalidateQueries({ queryKey: ['ai', 'providers', 'catalog'] });
    },
  });

  return {
    data: statusQuery.data,
    isLoading: statusQuery.isLoading,
    isFetchingStatus: statusQuery.isFetching,
    statusError: statusQuery.error,
    refetchStatus: statusQuery.refetch,
    signIn: signInMutation,
    signOut: signOutMutation,
  };
}
