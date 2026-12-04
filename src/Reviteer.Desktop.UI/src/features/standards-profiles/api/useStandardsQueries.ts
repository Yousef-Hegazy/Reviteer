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
    mutationFn: (filePath?: string) => importPdfStandards(filePath),
  });
}

export function useRescanPdfRulesMutation() {
  return useMutation({
    mutationFn: ({
      filePath,
      rules,
    }: {
      filePath: string;
      rules: readonly ExtractedPdfRule[];
    }) => rescanLowConfidencePdfRules(filePath, rules),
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
