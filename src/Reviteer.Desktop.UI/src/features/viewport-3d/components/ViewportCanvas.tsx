import { useEffect, useRef, useState } from 'react';
import { Canvas } from '@react-three/fiber';
import { useQueryClient } from '@tanstack/react-query';
import { AlertCircle, Box, Loader2, RefreshCw, XCircle } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { usePreflightValidationState } from '@/features/preflight-exceptions/api/usePreflightExceptions';
import { AmberExceptionDrawer } from '@/features/preflight-exceptions/components/AmberExceptionDrawer';
import { PreflightStatusTrigger } from '@/features/preflight-exceptions/components/PreflightStatusTrigger';
import { useCancelValidationMutation } from '@/features/project-import/api/useConversionPipeline';
import { AddDrawingButton } from '@/features/project-import/components/AddDrawingButton';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import { useConversionMode } from '@/features/guided-conversion/store/useConversionMode';
import { previewFixture } from '@/features/viewport-3d/api/previewFixture';
import {
  PREVIEW_IPC_TIMEOUT_MS,
  useViewportModelQuery,
  VIEWPORT_PREVIEW_QUERY_KEY,
} from '@/features/viewport-3d/api/useViewportModelQuery';
import { ViewportScene } from '@/features/viewport-3d/components/ViewportScene';
import {
  ViewportLabelsOverlay,
  type LabelCameraProjector,
} from '@/features/viewport-3d/components/ViewportLabelsOverlay';
import { useViewportStore } from '@/features/viewport-3d/store/useViewportStore';
import type { GeometryResponse } from '@/features/viewport-3d/workers/geometryBuilder';
import type { GeometryWorkerMessage } from '@/features/viewport-3d/workers/geometryWorker';
import { photinoBridge } from '@/shared/bridge/photinoBridge';
import { describeUserFacingError } from '@/shared/bridge/userFacingError';
import { useShellStore } from '@/shared/stores/useShellStore';
import { Button } from '@/shared/ui/button';
import { Progress } from '@/shared/ui/progress';

type WorkerState =
  | { status: 'idle'; requestId: null; data: null; error: null }
  | { status: 'loading'; requestId: string; data: null; error: null }
  | { status: 'ready'; requestId: string; data: GeometryResponse; error: null }
  | { status: 'error'; requestId: string; data: null; error: string };

const IDLE_WORKER_STATE: WorkerState = {
  status: 'idle',
  requestId: null,
  data: null,
  error: null,
};

function hasRenderableGeometry(geometry: GeometryResponse): boolean {
  const batches = [
    ...Object.values(geometry.cad),
    ...Object.values(geometry.walls),
    ...Object.values(geometry.columns),
  ];
  return (
    batches.some((batch) => batch.indices.length > 0 && batch.positions.length > 0) ||
    (geometry.textLabels?.length ?? 0) > 0
  );
}

function isWorkerErrorPayload(message: GeometryWorkerMessage): message is { id: string; error: string } {
  return 'error' in message && typeof message.error === 'string';
}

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
  const [workerState, setWorkerState] = useState<WorkerState>(IDLE_WORKER_STATE);
  const [workerRetry, setWorkerRetry] = useState(0);
  const workerSeqRef = useRef(0);
  const activeWorkerRef = useRef<Worker | null>(null);
  const labelProjectorRef = useRef<LabelCameraProjector | null>(null);
  const previewProgress = useViewportStore((s) => s.previewProgress);
  const previewCancelled = useViewportStore((s) => s.previewCancelled);
  const setPreviewCancelled = useViewportStore((s) => s.setPreviewCancelled);
  const mode = useShellStore((s) => s.cameraMode);
  const setMode = useShellStore((s) => s.setCameraMode);
  const grid = useViewportStore((s) => s.grid);
  const toggleGrid = useViewportStore((s) => s.toggleGrid);
  const xref = useViewportStore((s) => s.xref);
  const toggleXref = useViewportStore((s) => s.toggleXref);
  const labelsVisible = useViewportStore((s) => s.labels);
  const toggleLabels = useViewportStore((s) => s.toggleLabels);
  const zoom = useViewportStore((s) => s.zoom);
  const setZoom = useViewportStore((s) => s.setZoom);
  const fit = useViewportStore((s) => s.fit);
  const selected = useViewportStore((s) => s.selected);

  useEffect(() => {
    if (!preview || previewQuery.isError || previewCancelled) {
      setWorkerState(IDLE_WORKER_STATE);
      return;
    }

    const requestId = `preview-${++workerSeqRef.current}`;
    const { validationRevision: revAtPost, importRevision: impRevAtPost } =
      useProjectImportStore.getState();
    const isRevisionStale = () => {
      const current = useProjectImportStore.getState();
      return current.validationRevision !== revAtPost || current.importRevision !== impRevAtPost;
    };
    setWorkerState({ status: 'loading', requestId, data: null, error: null });

    let disposed = false;
    let worker: Worker;
    try {
      worker = new Worker(new URL('../workers/geometryWorker.ts', import.meta.url), { type: 'module' });
      activeWorkerRef.current = worker;
    } catch (error) {
      setWorkerState({
        status: 'error',
        requestId,
        data: null,
        error: error instanceof Error ? error.message : '',
      });
      return;
    }

    worker.onmessage = (event: MessageEvent<GeometryWorkerMessage>) => {
      if (disposed || !event.data) return;
      if (event.data.id !== requestId) return;
      if (isRevisionStale()) {
        // A stale result must not leave the spinner up: re-run against the current revision.
        disposed = true;
        setWorkerRetry((count) => count + 1);
        return;
      }
      if (isWorkerErrorPayload(event.data)) {
        setWorkerState({
          status: 'error',
          requestId,
          data: null,
          error: event.data.error,
        });
        return;
      }
      setWorkerState({
        status: 'ready',
        requestId,
        data: event.data,
        error: null,
      });
    };

    worker.onerror = (event: ErrorEvent) => {
      if (disposed) return;
      if (isRevisionStale()) {
        disposed = true;
        setWorkerRetry((count) => count + 1);
        return;
      }
      setWorkerState({
        status: 'error',
        requestId,
        data: null,
        error: event.message || '',
      });
    };

    worker.onmessageerror = () => {
      if (disposed) return;
      if (isRevisionStale()) {
        disposed = true;
        setWorkerRetry((count) => count + 1);
        return;
      }
      setWorkerState({
        status: 'error',
        requestId,
        data: null,
        error: '',
      });
    };

    try {
      if (preview.rawJsonChunks && preview.rawJsonChunks.length > 0) {
        worker.postMessage({
          id: requestId,
          rawJsonChunks: preview.rawJsonChunks,
        });
      } else {
        worker.postMessage({
          id: requestId,
          entities: preview.rawCadGraph.entities,
          blocks: preview.rawCadGraph.blocks,
          textLabels: 'textLabels' in preview.rawCadGraph ? (preview.rawCadGraph.textLabels ?? []) : [],
          walls: preview.semanticModel.walls,
          openings: preview.semanticModel.openings,
          levels: preview.semanticModel.levels,
          rooms: preview.semanticModel.rooms,
          columns: preview.semanticModel.columns,
          slabs: preview.semanticModel.floorSlabs,
          roofs: preview.semanticModel.roofs,
          shaftOpenings: preview.semanticModel.shaftOpenings,
        });
      }
    } catch (error) {
      setWorkerState({
        status: 'error',
        requestId,
        data: null,
        error: error instanceof Error ? error.message : '',
      });
    }

    return () => {
      disposed = true;
      workerSeqRef.current += 1;
      if (activeWorkerRef.current === worker) {
        activeWorkerRef.current = null;
      }
      worker.terminate();
    };
  }, [preview, previewCancelled, previewQuery.isError, workerRetry]);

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
        setWorkerRetry((count) => count + 1);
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
      setWorkerRetry((count) => count + 1);
    }
  };

  const handleCancel = () => {
    if (isValidating) {
      cancelValidationMutation.mutate();
      return;
    }
    workerSeqRef.current += 1;
    if (activeWorkerRef.current) {
      activeWorkerRef.current.terminate();
      activeWorkerRef.current = null;
    }
    setWorkerState(IDLE_WORKER_STATE);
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
      className="relative h-full w-full flex-1 bg-viewport-bg"
      data-viewport-state={viewportState}
    >
      <div className="absolute inset-x-0 top-0 z-10 flex flex-wrap items-center justify-between gap-2 border-b bg-card px-4 py-2 text-xs">
        <span>
          {preview === previewFixture
            ? t('viewport.level')
            : (preview?.levelName ?? preview?.semanticModel.levels[0]?.name ?? t('viewport.level'))}{' '}
          · 1:50 · {t('viewport.units')}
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

      {viewportState === 'loading' && (
        <div
          role="status"
          aria-live="polite"
          data-testid="viewport-state-loading"
          className="pointer-events-none absolute inset-0 z-10 flex items-center justify-center p-6"
        >
          <div className="pointer-events-auto flex w-full max-w-sm flex-col items-center gap-2.5 rounded-lg border border-border bg-card px-5 py-4 text-center shadow-sm">
            <Loader2 className="size-5 animate-spin text-primary" aria-hidden="true" />
            <p className="text-sm font-medium text-foreground">
              {t('viewport.states.loadingTitle')}
            </p>
            <p className="text-xs text-muted-foreground">
              {loadingDetail}
            </p>
            {transferPercent !== null && (
              <Progress value={transferPercent} className="h-1.5 w-full" />
            )}
            <Button
              type="button"
              size="xs"
              variant="outline"
              onClick={handleCancel}
              className="gap-1.5 text-xs"
            >
              <XCircle className="size-3.5" aria-hidden="true" />
              <span>{t('viewport.states.cancel')}</span>
            </Button>
          </div>
        </div>
      )}

      {viewportState === 'cancelled' && (
        <div
          role="status"
          data-testid="viewport-state-cancelled"
          className="pointer-events-none absolute inset-0 z-10 flex items-center justify-center p-6"
        >
          <div className="pointer-events-auto flex max-w-sm flex-col items-center gap-2.5 rounded-lg border border-border bg-card px-5 py-4 text-center shadow-sm">
            <XCircle className="size-5 text-muted-foreground" aria-hidden="true" />
            <p className="text-sm font-medium text-foreground">
              {t('viewport.states.cancelledTitle')}
            </p>
            <p className="text-xs text-muted-foreground">
              {t('viewport.states.cancelledDesc')}
            </p>
            <Button
              type="button"
              size="sm"
              variant="outline"
              onClick={handleRetry}
              className="gap-1.5 text-xs"
            >
              <RefreshCw className="size-3.5" aria-hidden="true" />
              <span>{t('viewport.states.retry')}</span>
            </Button>
          </div>
        </div>
      )}

      {viewportState === 'error' && (
        <div
          role="alert"
          data-testid="viewport-state-error"
          className="pointer-events-none absolute inset-0 z-10 flex items-center justify-center p-6"
        >
          <div className="pointer-events-auto flex max-w-sm flex-col items-center gap-2.5 rounded-lg border border-status-red-border bg-card px-5 py-4 text-center shadow-sm">
            <AlertCircle className="size-5 text-status-red" aria-hidden="true" />
            <p className="text-sm font-medium text-foreground">
              {isWorkerError
                ? t('viewport.states.workerErrorTitle')
                : t('viewport.states.loadErrorTitle')}
            </p>
            <p className="text-xs whitespace-normal break-words text-muted-foreground">
              {errorInfo.message}
            </p>
            {errorInfo.detail && (
              <details className="w-full text-start text-xs text-muted-foreground">
                <summary className="cursor-pointer">{t('errors.details')}</summary>
                <pre className="mt-1 max-h-24 overflow-auto whitespace-pre-wrap break-all font-mono">{errorInfo.detail}</pre>
              </details>
            )}
            <Button
              type="button"
              size="sm"
              variant="outline"
              onClick={handleRetry}
              className="gap-1.5 text-xs"
            >
              <RefreshCw className="size-3.5" aria-hidden="true" />
              <span>{t('viewport.states.retry')}</span>
            </Button>
          </div>
        </div>
      )}

      {viewportState === 'empty' && (
        <div
          role="status"
          data-testid="viewport-state-empty"
          className="pointer-events-none absolute inset-0 z-10 flex items-center justify-center p-6"
        >
          <div className="pointer-events-auto flex max-w-sm flex-col items-center gap-2 rounded-lg border border-border bg-card px-5 py-4 text-center shadow-sm">
            <Box className="size-5 text-muted-foreground" aria-hidden="true" />
            <p className="text-sm font-medium text-foreground">
              {t('viewport.states.emptyTitle')}
            </p>
            <p className="text-xs text-muted-foreground">{emptyMessage}</p>
            {!hasDrawing && (
              <>
                {guidedMode && (
                  <p data-testid="viewport-empty-guided-hint" className="text-xs text-muted-foreground">
                    {t('viewport.states.emptyGuidedHint')}
                  </p>
                )}
                <AddDrawingButton size="lg" />
              </>
            )}
          </div>
        </div>
      )}

      {viewportState === 'ready' && (
        <span data-testid="viewport-state-ready" className="sr-only">
          {t('viewport.states.readyLabel')}
        </span>
      )}

      <AmberExceptionDrawer />

      <div
        role="group"
        aria-label={t('viewport.projection')}
        className="absolute bottom-4 start-1/2 z-10 flex -translate-x-1/2 flex-wrap items-center gap-1 rounded-lg border bg-card p-1 shadow-md rtl:translate-x-1/2"
      >
        <Button type="button" size="sm" variant={mode === '2d' ? 'default' : 'ghost'} aria-pressed={mode === '2d'} onClick={() => setMode('2d')}>{t('viewport.plan')}</Button>
        <Button type="button" size="sm" variant={mode === '3d' ? 'default' : 'ghost'} aria-pressed={mode === '3d'} onClick={() => setMode('3d')}>{t('viewport.bim')}</Button>
        <Button type="button" size="sm" variant="ghost" onClick={fit}>{t('viewport.fit')}</Button>
        <Button type="button" size="sm" variant={grid ? 'secondary' : 'ghost'} aria-pressed={grid} onClick={toggleGrid}>{t('viewport.grid')}</Button>
        <Button type="button" size="sm" variant={xref ? 'secondary' : 'ghost'} aria-pressed={xref} onClick={toggleXref}>{t('viewport.xref')}</Button>
        <Button type="button" size="sm" variant={labelsVisible ? 'secondary' : 'ghost'} aria-pressed={labelsVisible} onClick={toggleLabels}>{t('viewport.labels')}</Button>
        <Button type="button" size="icon-sm" variant="ghost" aria-label={t('viewport.zoomOut')} onClick={() => setZoom(zoom - 25)}>−</Button>
        <span className="font-mono text-xs tabular-nums">{zoom}%</span>
        <Button type="button" size="icon-sm" variant="ghost" aria-label={t('viewport.zoomIn')} onClick={() => setZoom(zoom + 25)}>+</Button>
      </div>
    </div>
  );
}

function formatCoords(c: { x: number; y: number; z: number }) {
  return `X: ${c.x.toFixed(0)} Y: ${c.y.toFixed(0)} Z: ${c.z.toFixed(0)}`;
}

/** Coordinates are written straight to the DOM; pointer moves never re-render React. */
function Coordinates() {
  const { t } = useTranslation();
  const valueRef = useRef<HTMLSpanElement>(null);
  useEffect(() => {
    const write = (c: { x: number; y: number; z: number }) => {
      if (valueRef.current) valueRef.current.textContent = formatCoords(c);
    };
    write(useViewportStore.getState().coords);
    return useViewportStore.subscribe((state, prev) => {
      if (state.coords !== prev.coords) write(state.coords);
    });
  }, []);
  return (
    <span className="font-mono tabular-nums" dir="ltr">
      {t('viewport.coords')} <span ref={valueRef} data-testid="viewport-coords">{formatCoords({ x: 0, y: 0, z: 0 })}</span>
    </span>
  );
}
