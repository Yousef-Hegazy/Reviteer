import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  approveLocalBuild,
  cancelLocalBuild,
  consentToPartialExport,
  getLocalBuildStatus,
  reopenLocalBuildForQa,
  reviewLocalBuild,
  startApprovedLocalBuild,
} from '@/features/project-import/api/buildAuthorityIpc';
import { useBuildAuthorityStore } from '@/features/project-import/store/useBuildAuthorityStore';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import type { LocalBuildJobRequest } from '@/shared/contracts/generated';

interface ReviewVariables {
  intentId: string;
  inputKey: string;
}

interface StartVariables extends ReviewVariables {
  overwriteExisting?: boolean;
}

function errorCode(error: unknown): string {
  if (!(error instanceof Error)) return 'LOCAL_BUILD_FAILED';
  return error.message.split(':', 1)[0] || 'LOCAL_BUILD_FAILED';
}

function buildJobRequest(accepted: {
  intentId: string;
  approvedRevision: number;
  approvedFingerprint: string;
}): LocalBuildJobRequest {
  return {
    intentId: accepted.intentId,
    approvedRevision: accepted.approvedRevision,
    approvedFingerprint: accepted.approvedFingerprint,
  };
}

function isRunning(status: string): boolean {
  const value = status.toLowerCase();
  return value === 'running' || value === 'queued' || value === 'accepted' || value === 'inprogress';
}

export function useBuildAuthority() {
  const client = useQueryClient();
  const review = useMutation({
    mutationFn: ({ intentId }: ReviewVariables) => reviewLocalBuild({ intentId }),
    onMutate: ({ intentId, inputKey }) => {
      useBuildAuthorityStore.getState().beginReview(intentId, inputKey);
    },
    onSuccess: (result, variables) => {
      useBuildAuthorityStore.getState().setReview(result, variables.inputKey);
      if (result.outputExists && !result.overwriteApproved) {
        useProjectImportStore.getState().failJobStart('OUTPUT_FILE_EXISTS');
      }
    },
    onError: (error) => {
      const code = errorCode(error);
      useBuildAuthorityStore.getState().setError(code);
      useProjectImportStore.getState().failJobStart(error instanceof Error ? error.message : code);
    },
  });

  const start = useMutation({
    mutationFn: async ({ intentId, inputKey, overwriteExisting = false }: StartVariables) => {
      const state = useBuildAuthorityStore.getState();
      const sameWorkflow = state.intentId === intentId && state.inputKey === inputKey;
      const displayed = sameWorkflow ? state.review : null;
      if (!sameWorkflow) state.beginReview(intentId, inputKey);

      const current = await reviewLocalBuild({ intentId });
      if (displayed && (current.revision !== displayed.revision || current.fingerprint !== displayed.fingerprint)) {
        throw new Error('REVALIDATION_REQUIRED: The preview changed. Validate and review it again.');
      }
      useBuildAuthorityStore.getState().setReview(current, inputKey);
      if (current.outputExists && !overwriteExisting) {
        throw new Error('OVERWRITE_APPROVAL_REQUIRED: Choose another output or approve overwrite.');
      }

      const expected = {
        intentId,
        expectedRevision: current.revision,
        expectedFingerprint: current.fingerprint,
      };
      await approveLocalBuild({ ...expected, overwriteExisting });
      if (current.hasPartialContent) {
        await consentToPartialExport({ ...expected, allowPartialExport: true });
      }
      const accepted = await startApprovedLocalBuild(expected);
      if (accepted.approvedRevision !== current.revision || accepted.approvedFingerprint !== current.fingerprint) {
        throw new Error('REVALIDATION_REQUIRED: The accepted build does not match the reviewed preview.');
      }
      return { accepted, inputKey };
    },
    onMutate: () => useProjectImportStore.getState().beginJobStart(),
    onSuccess: ({ accepted, inputKey }) => {
      useBuildAuthorityStore.getState().setAccepted(accepted);
      useProjectImportStore.getState().startJob(accepted.jobId, Date.now(), inputKey);
      void client.invalidateQueries({ queryKey: ['local-build-status', accepted.intentId] });
    },
    onError: (error) => {
      const code = errorCode(error);
      useBuildAuthorityStore.getState().setError(code);
      if (code === 'REVALIDATION_REQUIRED' || code === 'REVIEW_REQUIRED') {
        useBuildAuthorityStore.getState().invalidateReview();
        useProjectImportStore.getState().failJobStart('REVALIDATION_REQUIRED');
      } else if (code === 'OVERWRITE_APPROVAL_REQUIRED') {
        useProjectImportStore.getState().failJobStart('OUTPUT_FILE_EXISTS');
      } else {
        useProjectImportStore.getState().failJobStart(error instanceof Error ? error.message : code);
      }
    },
  });

  const accepted = useBuildAuthorityStore((state) => state.accepted);
  const jobStatus = useProjectImportStore((state) => state.jobStatus);
  const status = useQuery({
    queryKey: ['local-build-status', accepted?.intentId ?? '', accepted?.approvedRevision ?? 0],
    enabled: Boolean(accepted) && jobStatus === 'running',
    queryFn: async () => {
      const currentAccepted = useBuildAuthorityStore.getState().accepted;
      if (!currentAccepted) throw new Error('No accepted local build is available.');
      const result = await getLocalBuildStatus(buildJobRequest(currentAccepted));
      // Write the host snapshot where it is fetched (not via a copy-effect) so the stores cannot drift (FE-33).
      if (result.jobId === useBuildAuthorityStore.getState().accepted?.jobId) {
        useBuildAuthorityStore.getState().setStatus(result);
        useProjectImportStore.getState().applyLocalBuildStatus(result);
      }
      return result;
    },
    refetchInterval: (query) => !query.state.data || isRunning(query.state.data.status) ? 350 : false,
    retry: false,
  });

  return { review, start, status };
}

export function useCancelLocalBuildMutation() {
  const client = useQueryClient();
  const accepted = useBuildAuthorityStore((state) => state.accepted);
  return useMutation({
    mutationFn: async (jobId: string) => {
      if (!accepted || accepted.jobId !== jobId) throw new Error('BUILD_NOT_ACCEPTED');
      return cancelLocalBuild(buildJobRequest(accepted));
    },
    onSuccess: (result) => {
      if (result.cancelled) {
        useProjectImportStore.getState().markCancelled();
        void client.invalidateQueries({ queryKey: ['local-build-status', accepted?.intentId ?? ''] });
      }
    },
  });
}

export function useReopenLocalBuildQaMutation() {
  const accepted = useBuildAuthorityStore((state) => state.accepted);
  return useMutation({
    mutationFn: async () => {
      if (!accepted) throw new Error('BUILD_NOT_ACCEPTED');
      const currentStatus = useBuildAuthorityStore.getState().status;
      if (!currentStatus?.outputAvailable) throw new Error('QA_OUTPUT_UNAVAILABLE');
      return reopenLocalBuildForQa(buildJobRequest(accepted));
    },
    onSuccess: (result) => useBuildAuthorityStore.getState().setQa(result),
    onError: (error) => useBuildAuthorityStore.getState().setError(errorCode(error)),
  });
}

/**
 * Records the explicit "build what is ready" consent for the current reviewed revision.
 * Resolves false when the output already exists; the review drawer then collects the
 * overwrite decision and re-issues the partial consent itself.
 */
export function usePartialExportConsentMutation() {
  return useMutation({
    mutationFn: async ({ intentId }: { intentId: string }) => {
      const current = await reviewLocalBuild({ intentId });
      if (!current.hasPartialContent || current.outputExists) return false;
      const expected = {
        intentId,
        expectedRevision: current.revision,
        expectedFingerprint: current.fingerprint,
      };
      await approveLocalBuild({ ...expected, overwriteExisting: false });
      await consentToPartialExport({ ...expected, allowPartialExport: true });
      return true;
    },
  });
}
