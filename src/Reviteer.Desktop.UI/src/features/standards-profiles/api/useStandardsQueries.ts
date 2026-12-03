import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  confirmPdfRulesToProfile,
  deleteStandardsProfile,
  importPdfStandards,
  listStandardsProfiles,
  rescanLowConfidencePdfRules,
  saveStandardsProfile,
} from '@/features/standards-profiles/api/standardsIpc';
import type {
  ConfirmPdfRulesInput,
  ExtractedPdfRule,
  SaveStandardsProfileInput,
} from '@/features/standards-profiles/types';
import { queryKeys } from '@/shared/query/queryClient';

export function useStandardsProfilesQuery() {
  return useQuery({
    queryKey: queryKeys.standards.profiles(),
    queryFn: listStandardsProfiles,
  });
}

export function useSaveStandardsProfileMutation() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (input: SaveStandardsProfileInput) => saveStandardsProfile(input),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: queryKeys.standards.all });
      void queryClient.invalidateQueries({ queryKey: queryKeys.projectImport.profiles() });
    },
  });
}

export function useDeleteStandardsProfileMutation() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (profileId: string) => deleteStandardsProfile(profileId),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: queryKeys.standards.all });
      void queryClient.invalidateQueries({ queryKey: queryKeys.projectImport.profiles() });
    },
  });
}

export function useImportPdfStandardsMutation() {
  return useMutation({
    mutationFn: (fileName: string) => importPdfStandards(fileName),
  });
}

export function useRescanPdfRulesMutation() {
  return useMutation({
    mutationFn: ({
      fileName,
      rules,
    }: {
      fileName: string;
      rules: readonly ExtractedPdfRule[];
    }) => rescanLowConfidencePdfRules(fileName, rules),
  });
}

export function useConfirmPdfRulesMutation() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (input: ConfirmPdfRulesInput) => confirmPdfRulesToProfile(input),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: queryKeys.standards.all });
      void queryClient.invalidateQueries({ queryKey: queryKeys.projectImport.profiles() });
    },
  });
}
