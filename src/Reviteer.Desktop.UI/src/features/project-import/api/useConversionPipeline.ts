import { useEffect } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { clearConversionPreview } from '@/features/project-import/api/previewSessionIpc';
import {
  browseCadFilesFromHost,
  browseOutputPathFromHost,
  buildConversionRequest,
  buildCoordinationOverrides,
  cancelConversionJob,
  getConversionInputKey,
  inspectCadCoordination,
  openOutputInRevit,
  pollConversionJob,
  resolveOutputPathFromHost,
  startConversionJob,
  validateConversionInputs,
} from '@/features/project-import/api/projectImportIpc';
import { useFirmProfilesQuery } from '@/features/project-import/api/useFirmProfilesQuery';
import { PREFLIGHT_QUERY_KEY } from '@/features/preflight-exceptions/api/usePreflightExceptions';
import { usePreflightStore } from '@/features/preflight-exceptions/store/usePreflightStore';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import { useBuildAuthorityStore } from '@/features/project-import/store/useBuildAuthorityStore';
import type { CadCoordinationDecision } from '@/shared/contracts/generated';
import type { ConversionStartRequest } from '@/features/project-import/types';
import { VIEWPORT_PREVIEW_QUERY_KEY } from '@/features/viewport-3d/api/useViewportModelQuery';
import { queryKeys } from '@/shared/query/queryClient';
import { useShellStore } from '@/shared/stores/useShellStore';

export function useCurrentConversionRequest() {
  const files = useProjectImportStore((s) => s.files);
  const selectedProfileId = useProjectImportStore((s) => s.selectedProfileId);
  const templateOverride = useProjectImportStore((s) => s.templateOverride);
  const outputPath = useProjectImportStore((s) => s.outputPath);
  const requireCoordinateAlignment = useProjectImportStore((s) => s.requireCoordinateAlignment);
  const arabicCadNormalization = useShellStore((s) => s.arabicCadNormalization);
  const { data: profiles = [] } = useFirmProfilesQuery();
  const baseRequest = buildConversionRequest(
    files,
    profiles,
    selectedProfileId,
    outputPath,
    arabicCadNormalization,
    requireCoordinateAlignment,
  );
  const request = baseRequest && templateOverride ? { ...baseRequest, templatePath: templateOverride } : baseRequest;
  const inputKey = getConversionInputKey(request);
  const selectedProfile = profiles.find((p) => p.id === selectedProfileId) ?? profiles[0];
  return { request, inputKey, selectedProfile, profiles };
}

export function useCadCoordinationQuery() {
  const { selectedProfile } = useCurrentConversionRequest();
  const files = useProjectImportStore((s) => s.files);
  const requireCoordinateAlignment = useProjectImportStore((s) => s.requireCoordinateAlignment);
  const arabicCadNormalization = useShellStore((s) => s.arabicCadNormalization);
  const overrides = buildCoordinationOverrides(files);
  const cadPaths = files.map((f) => f.path);
  const requestPayload = {
    cadPaths,
    overrides: overrides ?? null,
    arabicCadNormalization,
    requireCoordinateAlignment,
    profilePath: selectedProfile?.path ?? null,
  };

  const query = useQuery({
    queryKey: ['project-import', 'coordination', requestPayload],
    enabled: files.length > 0,
    queryFn: () => inspectCadCoordination(requestPayload),
  });

  return query;
}

/**
 * Coordination decision for the current inputs. Derived from the TanStack Query result (the single source of
 * truth for host inspection); the store value is only a fallback for the validation outcome (FE-33).
 */
export function useCoordinationDecision(): CadCoordinationDecision | null {
  const query = useCadCoordinationQuery();
  const stored = useProjectImportStore((s) => s.coordinationDecision);
  return query.data ?? stored;
}

export function useBrowseCadMutation() {
  const addFiles = useProjectImportStore((s) => s.addFiles);
  const setOutputPath = useProjectImportStore((s) => s.setOutputPath);

  return useMutation({
    mutationFn: browseCadFilesFromHost,
    onSuccess: async (files) => {
      if (files && files.length > 0) {
        addFiles(files);
        const currentFiles = useProjectImportStore.getState().files;
        if (currentFiles.length > 0) {
          const resolved = await resolveOutputPathFromHost(currentFiles.map((f) => f.path)).catch(() => null);
          if (resolved) {
            setOutputPath(resolved.outputPath, resolved.autoRenamedFrom, resolved.defaultOutputExists);
          }
        }
      }
    },
  });
}

/** CORE-01: "Save as new" asks the host for the next free `_reviteer_N` name only on explicit request. */
export function useSaveAsNewOutputMutation() {
  const setOutputPath = useProjectImportStore((s) => s.setOutputPath);

  return useMutation({
    mutationFn: () =>
      resolveOutputPathFromHost(
        useProjectImportStore.getState().files.map((f) => f.path),
        true,
      ),
    onSuccess: (resolved) => {
      if (resolved) {
        setOutputPath(resolved.outputPath, resolved.autoRenamedFrom, false);
      }
    },
  });
}

export function useBrowseOutputMutation() {
  const setOutputPath = useProjectImportStore((s) => s.setOutputPath);

  return useMutation({
    mutationFn: (currentOutputPath?: string) => browseOutputPathFromHost(currentOutputPath),
    onSuccess: (selected) => {
      if (selected?.path) {
        setOutputPath(selected.path, null, false);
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
    onMutate: (request) => {
      const inputKey = getConversionInputKey(request);
      startValidation(inputKey);
      const revision = useProjectImportStore.getState().validationRevision;
      void queryClient.cancelQueries({ queryKey: PREFLIGHT_QUERY_KEY });
      void queryClient.cancelQueries({ queryKey: VIEWPORT_PREVIEW_QUERY_KEY });
      queryClient.removeQueries({ queryKey: PREFLIGHT_QUERY_KEY });
      queryClient.removeQueries({ queryKey: VIEWPORT_PREVIEW_QUERY_KEY });
      return { inputKey, revision };
    },
    onSuccess: (outcome, _request, context) => {
      if (context && useProjectImportStore.getState().validationRevision !== context.revision) {
        return;
      }
      finishValidation(outcome, context?.inputKey, context?.revision);
      if (outcome.coordination) {
        useProjectImportStore.getState().setCoordinationDecision(outcome.coordination);
      }
      if (outcome.valid) {
        queryClient.removeQueries({ queryKey: PREFLIGHT_QUERY_KEY });
        queryClient.removeQueries({ queryKey: VIEWPORT_PREVIEW_QUERY_KEY });
        void queryClient.invalidateQueries({ queryKey: VIEWPORT_PREVIEW_QUERY_KEY });
        void queryClient.invalidateQueries({ queryKey: PREFLIGHT_QUERY_KEY });
      }
    },
    onError: (error, _request, context) => {
      if (context && useProjectImportStore.getState().validationRevision !== context.revision) {
        return;
      }
      failValidation(error instanceof Error ? error.message : 'Validation failed.', context?.revision);
    },
  });
}

export function useStartConversionMutation() {
  const beginJobStart = useProjectImportStore((s) => s.beginJobStart);
  const startJob = useProjectImportStore((s) => s.startJob);
  const failJobStart = useProjectImportStore((s) => s.failJobStart);

  return useMutation({
    mutationFn: async (request: ConversionStartRequest) => {
      const state = useProjectImportStore.getState();
      if (state.isStartingJob || state.jobStatus === 'running' || state.jobStatus === 'validating') {
        throw new Error('A conversion job is already in progress.');
      }
      const revisionAtStart = state.validationRevision;
      const inputKey = getConversionInputKey(request);
      beginJobStart();
      try {
        const reviewedFingerprint = state.validatedInputKey === inputKey ? state.reviewedFingerprint : undefined;
        const response = await startConversionJob(reviewedFingerprint ? { ...request, reviewedFingerprint } : request);
        if (useProjectImportStore.getState().validationRevision !== revisionAtStart) {
          void cancelConversionJob(response.id).catch(() => {});
          throw new Error('Conversion inputs changed before the job started.');
        }
        return { response, inputKey, revisionAtStart };
      } catch (error) {
        if (useProjectImportStore.getState().validationRevision === revisionAtStart) {
          failJobStart(error instanceof Error ? error.message : 'Could not start conversion.');
        }
        throw error;
      }
    },
    onSuccess: ({ response, inputKey, revisionAtStart }) => {
      if (useProjectImportStore.getState().validationRevision !== revisionAtStart) {
        return;
      }
      startJob(response.id, Date.now(), inputKey);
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

export function useCancelValidationMutation() {
  const queryClient = useQueryClient();
  const cancelValidation = useProjectImportStore((s) => s.cancelValidation);

  return useMutation({
    mutationFn: async () => {
      const { validationRevision, outputPath } = useProjectImportStore.getState();
      cancelValidation(validationRevision);
      void queryClient.cancelQueries({ queryKey: PREFLIGHT_QUERY_KEY });
      void queryClient.cancelQueries({ queryKey: VIEWPORT_PREVIEW_QUERY_KEY });
      queryClient.removeQueries({ queryKey: PREFLIGHT_QUERY_KEY });
      queryClient.removeQueries({ queryKey: VIEWPORT_PREVIEW_QUERY_KEY });
      await clearConversionPreview(outputPath ? [outputPath] : []);
    },
  });
}

export function useOpenInRevitMutation() {
  return useMutation({
    mutationFn: (path: string) => openOutputInRevit(path),
  });
}

export function useImportCacheCleanupEffect() {
  const queryClient = useQueryClient();
  const importRevision = useProjectImportStore((s) => s.importRevision);

  useEffect(() => {
    if (importRevision === 0) {
      return;
    }
    void queryClient.cancelQueries({ queryKey: PREFLIGHT_QUERY_KEY });
    void queryClient.cancelQueries({ queryKey: VIEWPORT_PREVIEW_QUERY_KEY });
    queryClient.removeQueries({ queryKey: PREFLIGHT_QUERY_KEY });
    queryClient.removeQueries({ queryKey: VIEWPORT_PREVIEW_QUERY_KEY });
  }, [importRevision, queryClient]);
}

export function useConversionPollQuery() {
  const queryClient = useQueryClient();
  const jobId = useProjectImportStore((s) => s.jobId);
  const jobStatus = useProjectImportStore((s) => s.jobStatus);
  const localAccepted = useBuildAuthorityStore((s) => s.accepted);
  const isLocalBuild = Boolean(localAccepted && localAccepted.jobId === jobId);
  const applyPollSnapshot = useProjectImportStore((s) => s.applyPollSnapshot);
  const tickElapsed = useProjectImportStore((s) => s.tickElapsed);

  useEffect(() => {
    if (jobStatus !== 'running' && jobStatus !== 'validating') {
      return undefined;
    }
    const timer = setInterval(() => {
      tickElapsed(Date.now());
    }, 1000);
    return () => clearInterval(timer);
  }, [jobStatus, tickElapsed]);

  return useQuery({
    queryKey: queryKeys.projectImport.poll(jobId),
    enabled: Boolean(jobId) && jobStatus === 'running' && !isLocalBuild,
    refetchInterval: jobStatus === 'running' && !isLocalBuild ? 350 : false,
    queryFn: async () => {
      if (!jobId) {
        throw new Error('Conversion job ID is required.');
      }
      const polledJobId = jobId;
      const snapshot = await pollConversionJob(polledJobId);
      const current = useProjectImportStore.getState();
      if (current.jobStatus !== 'running' || current.jobId !== polledJobId) {
        return snapshot;
      }
      applyPollSnapshot(snapshot);
      if (snapshot.status === 'failed' && snapshot.error === 'NO_MAPPED_ELEMENTS') {
        queryClient.removeQueries({ queryKey: PREFLIGHT_QUERY_KEY });
        queryClient.removeQueries({ queryKey: VIEWPORT_PREVIEW_QUERY_KEY });
        void queryClient.invalidateQueries({ queryKey: PREFLIGHT_QUERY_KEY });
        void queryClient.invalidateQueries({ queryKey: VIEWPORT_PREVIEW_QUERY_KEY });
        usePreflightStore.getState().setDrawerOpen(true);
      }
      return snapshot;
    },
  });
}
