import { useEffect } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  browseCadFilesFromHost,
  cancelConversionJob,
  pollConversionJob,
  startConversionJob,
  validateConversionInputs,
} from '@/features/project-import/api/projectImportIpc';
import { usePreflightStore } from '@/features/preflight-exceptions/store/usePreflightStore';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import type { ConversionStartRequest } from '@/features/project-import/types';
import { queryKeys } from '@/shared/query/queryClient';

export function useBrowseCadMutation() {
  const addFiles = useProjectImportStore((s) => s.addFiles);

  return useMutation({
    mutationFn: browseCadFilesFromHost,
    onSuccess: (files) => {
      if (files && files.length > 0) {
        addFiles(files);
      }
    },
  });
}

export function useValidateConversionMutation() {
  const queryClient = useQueryClient();
  const startValidation = useProjectImportStore((s) => s.startValidation);
  const finishValidation = useProjectImportStore((s) => s.finishValidation);
  const failValidation = useProjectImportStore((s) => s.failValidation);

  return useMutation({
    mutationFn: (request: ConversionStartRequest) => validateConversionInputs(request),
    onMutate: () => {
      startValidation();
    },
    onSuccess: (outcome) => {
      finishValidation(outcome);
      if (outcome.valid) {
        void queryClient.invalidateQueries({ queryKey: ['viewport', 'preview'] });
        void queryClient.invalidateQueries({ queryKey: ['preflight', 'diagnostics'] });
      }
    },
    onError: (error) => {
      failValidation(error instanceof Error ? error.message : 'Validation failed.');
    },
  });
}

export function useStartConversionMutation() {
  const startJob = useProjectImportStore((s) => s.startJob);
  const failJobStart = useProjectImportStore((s) => s.failJobStart);

  return useMutation({
    mutationFn: (request: ConversionStartRequest) => startConversionJob(request),
    onSuccess: (response) => {
      startJob(response.id);
    },
    onError: (error) => {
      failJobStart(error instanceof Error ? error.message : 'Could not start conversion.');
    },
  });
}

export function useCancelConversionMutation() {
  const markCancelled = useProjectImportStore((s) => s.markCancelled);

  return useMutation({
    mutationFn: (jobId: string) => cancelConversionJob(jobId),
    onSuccess: () => {
      markCancelled();
    },
  });
}

export function useConversionPollQuery() {
  const queryClient = useQueryClient();
  const jobId = useProjectImportStore((s) => s.jobId);
  const jobStatus = useProjectImportStore((s) => s.jobStatus);
  const applyPollSnapshot = useProjectImportStore((s) => s.applyPollSnapshot);
  const tickElapsed = useProjectImportStore((s) => s.tickElapsed);

  useEffect(() => {
    if (jobStatus !== 'running') {
      return undefined;
    }
    const timer = setInterval(() => {
      tickElapsed(Date.now());
    }, 1000);
    return () => clearInterval(timer);
  }, [jobStatus, tickElapsed]);

  return useQuery({
    queryKey: queryKeys.projectImport.poll(jobId),
    enabled: Boolean(jobId) && jobStatus === 'running',
    refetchInterval: jobStatus === 'running' ? 350 : false,
    queryFn: async () => {
      if (!jobId) {
        throw new Error('Conversion job ID is required.');
      }
      const snapshot = await pollConversionJob(jobId);
      applyPollSnapshot(snapshot);
      if (snapshot.status === 'failed' && snapshot.error === 'NO_MAPPED_ELEMENTS') {
        void queryClient.invalidateQueries({ queryKey: ['preflight', 'diagnostics'] });
        void queryClient.invalidateQueries({ queryKey: ['viewport', 'preview'] });
        usePreflightStore.getState().setDrawerOpen(true);
      }
      return snapshot;
    },
  });
}
