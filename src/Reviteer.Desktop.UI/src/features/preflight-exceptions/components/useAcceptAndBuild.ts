import { useTranslation } from 'react-i18next';
import { useGuidedSession } from '@/features/guided-conversion/api/useGuidedQuestions';
import { useConversionMode } from '@/features/guided-conversion/store/useConversionMode';
import { useRevitStatus } from '@/features/health-shell/api/useRevitStatus';
import type { PreflightDiagnosticsSnapshot } from '@/features/preflight-exceptions/types';
import type { useBrowseOutputMutation, useValidateConversionMutation } from '@/features/project-import/api/useConversionPipeline';
import type { useBuildAuthority } from '@/features/project-import/api/useBuildAuthority';
import { useBuildAuthorityStore } from '@/features/project-import/store/useBuildAuthorityStore';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import type { ConversionStartRequest } from '@/features/project-import/types';

interface AcceptAndBuildParams {
  request: ConversionStartRequest | null;
  inputKey: string | null;
  validationRevision: number;
  needsValidation: boolean;
  isDiagnosticsError: boolean;
  data: PreflightDiagnosticsSnapshot | undefined;
  buildableCount: number;
  hasPendingScopeChange: boolean;
  scopeSyncError: string | null;
  isBuildSubmitting: boolean;
  hasCurrentBuildReview: boolean;
  outputPath: string;
  setBlockedReason: (reason: string | null) => void;
  closeDrawer: () => void;
  validateMutation: ReturnType<typeof useValidateConversionMutation>;
  reviewMutation: ReturnType<typeof useBuildAuthority>['review'];
  startMutation: ReturnType<typeof useBuildAuthority>['start'];
  browseOutputMutation: ReturnType<typeof useBrowseOutputMutation>;
}

/** Guard chain + start/revalidate flow behind the drawer's "Accept and build" button. */
export function useAcceptAndBuild(params: AcceptAndBuildParams): () => Promise<void> {
  const { t } = useTranslation();
  const mode = useConversionMode((s) => s.mode);
  const intent = useGuidedSession((s) => s.intent);
  const reviewApprovalEvidence = useGuidedSession((s) => s.reviewApprovalEvidence);
  const buildReview = useBuildAuthorityStore((s) => s.review);
  const revit = useRevitStatus();
  const {
    request,
    inputKey,
    validationRevision,
    needsValidation,
    isDiagnosticsError,
    data,
    buildableCount,
    hasPendingScopeChange,
    scopeSyncError,
    isBuildSubmitting,
    hasCurrentBuildReview,
    outputPath,
    setBlockedReason,
    closeDrawer,
    validateMutation,
    reviewMutation,
    startMutation,
    browseOutputMutation,
  } = params;

  const guidedApproved =
    mode === 'advanced' ||
    Boolean(
      intent &&
        reviewApprovalEvidence &&
        reviewApprovalEvidence.intentId === intent.id &&
        reviewApprovalEvidence.previewRevision === validationRevision &&
        intent.revision === validationRevision,
    );

  return async () => {
    if (isBuildSubmitting) {
      return;
    }
    if (hasPendingScopeChange) {
      setBlockedReason(t('preflight.scopeSyncPending'));
      return;
    }
    if (scopeSyncError) {
      setBlockedReason(scopeSyncError);
      return;
    }
    if (!request || !inputKey) {
      setBlockedReason(t('preflight.noFilesToBuild'));
      return;
    }
    if (needsValidation) {
      setBlockedReason(t('preflight.validationRequired'));
      return;
    }
    if (isDiagnosticsError || !data) {
      setBlockedReason(t('preflight.diagnosticsLoadFailed'));
      return;
    }
    if (data.redCount > 0) {
      setBlockedReason(t('preflight.blockingErrorsRemain'));
      return;
    }
    if (buildableCount === 0) {
      setBlockedReason(t('preflight.noBuildableElements'));
      return;
    }
    if (mode === 'simplified') {
      if (!guidedApproved) {
        setBlockedReason(t('guided.reviewRequired'));
        return;
      }
      const checked = await revit.refetch();
      if (checked.isError || checked.data?.connected !== true) {
        setBlockedReason(t('guided.disconnected'));
        return;
      }
      if (
        useProjectImportStore.getState().validationRevision !== validationRevision ||
        useGuidedSession.getState().intent?.revision !== validationRevision
      ) {
        setBlockedReason(t('preflight.validationRequired'));
        return;
      }
    }
    setBlockedReason(null);
    const overwriteApproved = useProjectImportStore.getState().overwriteApprovedPath === outputPath;
    if (hasCurrentBuildReview && buildReview?.outputExists && !buildReview.overwriteApproved && !overwriteApproved) {
      browseOutputMutation.mutate(outputPath);
      return;
    }
    const state = useBuildAuthorityStore.getState();
    const guidedIntentId = useGuidedSession.getState().intent?.id;
    const intentId =
      hasCurrentBuildReview && buildReview
        ? buildReview.intentId
        : state.inputKey === inputKey && state.intentId && (!guidedIntentId || guidedIntentId === state.intentId)
          ? state.intentId
          : (guidedIntentId ?? crypto.randomUUID());
    startMutation.mutate(
      { intentId, inputKey, overwriteExisting: overwriteApproved },
      {
        onSuccess: closeDrawer,
        onError: (buildError) => {
          if (buildError instanceof Error && buildError.message.startsWith('REVALIDATION_REQUIRED:')) {
            validateMutation.mutate(request, {
              onSuccess: (outcome) => {
                if (outcome.valid && useProjectImportStore.getState().validatedInputKey === inputKey) {
                  reviewMutation.mutate({ intentId, inputKey });
                }
              },
            });
          }
        },
      },
    );
  };
}
