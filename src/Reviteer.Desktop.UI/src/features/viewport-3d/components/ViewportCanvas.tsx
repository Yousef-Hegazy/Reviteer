import { useRef } from 'react';
import { Canvas } from '@react-three/fiber';
import { useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { usePreflightValidationState } from '@/features/preflight-exceptions/api/usePreflightExceptions';
import { AmberExceptionDrawer } from '@/features/preflight-exceptions/components/AmberExceptionDrawer';
import { PreflightStatusTrigger } from '@/features/preflight-exceptions/components/PreflightStatusTrigger';
import { useCancelValidationMutation } from '@/features/project-import/api/useConversionPipeline';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import { useConversionMode } from '@/features/guided-conversion/store/useConversionMode';
import { previewFixture } from '@/features/viewport-3d/api/previewFixture';
import {
  PREVIEW_IPC_TIMEOUT_MS,
  useViewportModelQuery,
  VIEWPORT_PREVIEW_QUERY_KEY,
} from '@/features/viewport-3d/api/useViewportModelQuery';
import { ViewportToolbar } from '@/features/viewport-3d/components/ViewportToolbar';
import { ViewportScene } from '@/features/viewport-3d/components/ViewportScene';
import { Coordinates } from '@/features/viewport-3d/components/ViewportCoordinates';
import {
  ViewportLabelsOverlay,
  type LabelCameraProjector,
} from '@/features/viewport-3d/components/ViewportLabelsOverlay';
import {
  ViewportStateOverlays,
  type ViewportStateKind,
} from '@/features/viewport-3d/components/ViewportStateOverlays';
import { hasRenderableGeometry, useGeometryWorker } from '@/features/viewport-3d/components/useGeometryWorker';
import { useViewportStore } from '@/features/viewport-3d/store/useViewportStore';
import { photinoBridge } from '@/shared/bridge/photinoBridge';
import { describeUserFacingError } from '@/shared/bridge/userFacingError';
import { useShellStore } from '@/shared/stores/useShellStore';

export function ViewportCanvas() {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const jobStatus = useProjectImportStore((s) => s.jobStatus);
  const hasDrawing = useProjectImportStore((s) => s.files.length > 0);
  const guidedMode = useConversionMode((s) => s.mode === 'simplified');
  const { needsValidation } = usePreflightValidationState();
  const previewQuery = useViewportModelQuery();
  const cancelValidationMutation = useCancelValidationMutation();
  const preview = previewQuery.data;
  const labelProjectorRef = useRef<LabelCameraProjector | null>(null);
  const previewProgress = useViewportStore((s) => s.previewProgress);
  const previewCancelled = useViewportStore((s) => s.previewCancelled);
  const setPreviewCancelled = useViewportStore((s) => s.setPreviewCancelled);
  const labelsVisible = useViewportStore((s) => s.labels);
  const mode = useShellStore((s) => s.cameraMode);
  const selected = useViewportStore((s) => s.selected);
  const { workerState, retry: retryWorker, cancelWorker } = useGeometryWorker(
    preview,
    previewQuery.isError,
    previewCancelled,
  );

  const isValidating = jobStatus === 'validating';
  const isQueryLoading = previewQuery.isFetching && !preview;
  const isWorkerLoading = Boolean(preview) && !previewQuery.isError && !previewCancelled && workerState.status === 'loading';
  const isLoading = !previewCancelled && (isValidating || isQueryLoading || isWorkerLoading);

  const isQueryError = !isValidating && previewQuery.isError;
  const isWorkerError = !isValidating && !isQueryError && Boolean(preview) && workerState.status === 'error';
  const isError = isQueryError || isWorkerError;
  const isCancelled = !isLoading && !isError && previewCancelled;

  const isReady =
    !isLoading &&
    !isError &&
    !isCancelled &&
    Boolean(preview) &&
    workerState.status === 'ready' &&
    hasRenderableGeometry(workerState.data);

  const viewportState = isLoading
    ? 'loading'
    : isError
      ? 'error'
      : isCancelled
        ? 'cancelled'
        : isReady
          ? 'ready'
          : 'empty';

  const translate = (key: string) => t(key);
  const errorInfo = isQueryError
    ? describeUserFacingError(previewQuery.error, 'viewport.states.loadErrorDesc', translate)
    : describeUserFacingError(
        workerState.status === 'error' ? workerState.error : null,
        'viewport.states.workerErrorDesc',
        translate,
      );

  const handleRetry = () => {
    if (isCancelled) {
      setPreviewCancelled(false);
      if (preview) {
        retryWorker();
      } else {
        void previewQuery.refetch();
      }
      return;
    }
    if (isQueryError) {
      void previewQuery.refetch();
      return;
    }
    if (isWorkerError) {
      retryWorker();
    }
  };

  const handleCancel = () => {
    if (isValidating) {
      cancelValidationMutation.mutate();
      return;
    }
    cancelWorker();
    setPreviewCancelled(true);
    void queryClient.cancelQueries({ queryKey: VIEWPORT_PREVIEW_QUERY_KEY });
    void photinoBridge
      .invoke('conversion.cancelPreview', { revision: preview?.revision ?? null }, PREVIEW_IPC_TIMEOUT_MS)
      .catch(() => {});
  };

  const loadingDetail = isValidating
    ? t('viewport.states.validatingDesc')
    : isWorkerLoading
      ? t('viewport.states.buildingGeometry')
      : previewProgress && previewProgress.total > 1
        ? t('viewport.states.transferringChunks', {
            loaded: previewProgress.loaded,
            total: previewProgress.total,
          })
        : t('viewport.states.loadingDesc');

  const transferPercent =
    previewProgress && previewProgress.total > 1
      ? Math.round((previewProgress.loaded / previewProgress.total) * 100)
      : null;

  const emptyMessage = needsValidation
    ? t('viewport.states.emptyNeedsValidation')
    : preview
      ? t('viewport.states.emptyNoGeometry')
      : t('viewport.states.emptyDesc');

  return (
    <div
      className="flex h-full w-full flex-1 flex-col bg-viewport-bg"
      data-viewport-state={viewportState}
    >
      <div className="flex shrink-0 flex-wrap items-center justify-between gap-2 border-b bg-card px-4 py-2 text-xs">
        <span>
          {preview === previewFixture
            ? t('viewport.level')
            : (preview?.levelName ?? preview?.semanticModel.levels[0]?.name ?? t('viewport.level'))}{' '}
          · {t('viewport.units')}
        </span>
        <Coordinates />
        <span className="font-mono tabular-nums">
          {selected
            ? `${t('viewport.selection')}: ${selected}`
            : preview === previewFixture
              ? t('viewport.sample')
              : ''}
        </span>
        <PreflightStatusTrigger />
      </div>

      <div className="relative min-h-0 flex-1">
      <Canvas frameloop="demand" dpr={[1, 2]} onPointerMissed={() => useViewportStore.getState().select(null)}>
        {isReady && workerState.status === 'ready' && preview && (
          <ViewportScene data={workerState.data} preview={preview} labelProjectorRef={labelProjectorRef} />
        )}
      </Canvas>

      {isReady && workerState.status === 'ready' && mode === '2d' && labelsVisible && (
        <ViewportLabelsOverlay
          labels={workerState.data.textLabels ?? []}
          bounds={workerState.data.bounds}
          projectorRef={labelProjectorRef}
        />
      )}

      <ViewportStateOverlays
        viewportState={viewportState as ViewportStateKind}
        loadingDetail={loadingDetail}
        transferPercent={transferPercent}
        isWorkerError={isWorkerError}
        errorInfo={errorInfo}
        emptyMessage={emptyMessage}
        hasDrawing={hasDrawing}
        guidedMode={guidedMode}
        onCancel={handleCancel}
        onRetry={handleRetry}
      />

      <AmberExceptionDrawer />

      <ViewportToolbar />
      </div>
    </div>
  );
}
