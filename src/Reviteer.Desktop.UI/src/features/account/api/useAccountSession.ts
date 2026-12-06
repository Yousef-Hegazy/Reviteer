import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { create } from 'zustand';
import { photinoBridge } from '@/shared/bridge/photinoBridge';
import type { AccountSessionStatus, AccountSignInRequest } from '@/shared/contracts/generated';

export const ACCOUNT_STATUS_QUERY_KEY = ['account', 'status'] as const;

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
      (await photinoBridge.invoke<AccountSessionStatus | undefined>('auth.status')) ?? null,
    staleTime: 30_000,
    retry: false,
  });

  const signInMutation = useMutation({
    mutationFn: (request: AccountSignInRequest) =>
      photinoBridge.invoke<AccountSessionStatus>('auth.signIn', request),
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
