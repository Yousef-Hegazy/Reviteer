import { useEffect, useRef, useState } from 'react';
import { Canvas } from '@react-three/fiber';
import { AlertCircle, Box, Loader2, RefreshCw } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { usePreflightValidationState } from '@/features/preflight-exceptions/api/usePreflightExceptions';
import { AmberExceptionDrawer } from '@/features/preflight-exceptions/components/AmberExceptionDrawer';
import { PreflightStatusTrigger } from '@/features/preflight-exceptions/components/PreflightStatusTrigger';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import { previewFixture } from '@/features/viewport-3d/api/previewFixture';
import { useViewportModelQuery } from '@/features/viewport-3d/api/useViewportModelQuery';
import { ViewportScene } from '@/features/viewport-3d/components/ViewportScene';
import { useViewportStore } from '@/features/viewport-3d/store/useViewportStore';
import type { GeometryResponse } from '@/features/viewport-3d/workers/geometryBuilder';
import type { GeometryWorkerMessage } from '@/features/viewport-3d/workers/geometryWorker';
import { useShellStore } from '@/shared/stores/useShellStore';
import { Button } from '@/shared/ui/button';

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
  return batches.some((batch) => batch.indices.length > 0 && batch.positions.length > 0);
}

function isWorkerErrorPayload(message: GeometryWorkerMessage): message is { id: string; error: string } {
  return 'error' in message && typeof message.error === 'string';
}

export function ViewportCanvas() {
  const { t } = useTranslation();
  const jobStatus = useProjectImportStore((s) => s.jobStatus);
  const { needsValidation } = usePreflightValidationState();
  const previewQuery = useViewportModelQuery();
  const preview = previewQuery.data;
  const [workerState, setWorkerState] = useState<WorkerState>(IDLE_WORKER_STATE);
  const [workerRetry, setWorkerRetry] = useState(0);
  const workerSeqRef = useRef(0);
  const mode = useShellStore((s) => s.cameraMode);
  const setMode = useShellStore((s) => s.setCameraMode);
  const grid = useViewportStore((s) => s.grid);
  const toggleGrid = useViewportStore((s) => s.toggleGrid);
  const xref = useViewportStore((s) => s.xref);
  const toggleXref = useViewportStore((s) => s.toggleXref);
  const zoom = useViewportStore((s) => s.zoom);
  const setZoom = useViewportStore((s) => s.setZoom);
  const fit = useViewportStore((s) => s.fit);
  const selected = useViewportStore((s) => s.selected);

  useEffect(() => {
    if (!preview || previewQuery.isError) {
      setWorkerState(IDLE_WORKER_STATE);
      return;
    }

    const requestId = `preview-${++workerSeqRef.current}`;
    setWorkerState({ status: 'loading', requestId, data: null, error: null });

    let disposed = false;
    let worker: Worker;
    try {
      worker = new Worker(new URL('../workers/geometryWorker.ts', import.meta.url), { type: 'module' });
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
      if (disposed || !event.data || event.data.id !== requestId) {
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
      if (disposed) {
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
      if (disposed) {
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
      worker.postMessage({
        id: requestId,
        entities: preview.rawCadGraph.entities,
        blocks: preview.rawCadGraph.blocks,
        walls: preview.semanticModel.walls,
        openings: preview.semanticModel.openings,
        levels: preview.semanticModel.levels,
        rooms: preview.semanticModel.rooms,
        columns: preview.semanticModel.columns,
        slabs: preview.semanticModel.floorSlabs,
      });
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
      worker.terminate();
    };
  }, [preview, previewQuery.isError, workerRetry]);

  const isValidating = jobStatus === 'validating';
  const isQueryLoading = previewQuery.isFetching && !preview;
  const isWorkerLoading = Boolean(preview) && !previewQuery.isError && workerState.status === 'loading';
  const isLoading = isValidating || isQueryLoading || isWorkerLoading;

  const isQueryError = !isValidating && previewQuery.isError;
  const isWorkerError = !isValidating && !isQueryError && Boolean(preview) && workerState.status === 'error';
  const isError = isQueryError || isWorkerError;

  const isReady =
    !isLoading &&
    !isError &&
    Boolean(preview) &&
    workerState.status === 'ready' &&
    hasRenderableGeometry(workerState.data);

  const viewportState = isLoading
    ? 'loading'
    : isError
      ? 'error'
      : isReady
        ? 'ready'
        : 'empty';

  const errorDetail = isQueryError
    ? (previewQuery.error instanceof Error && previewQuery.error.message
      ? previewQuery.error.message
      : t('viewport.states.loadErrorDesc'))
    : (workerState.status === 'error' && workerState.error
      ? workerState.error
      : t('viewport.states.workerErrorDesc'));

  const handleRetry = () => {
    if (isQueryError) {
      void previewQuery.refetch();
      return;
    }
    if (isWorkerError) {
      setWorkerRetry((count) => count + 1);
    }
  };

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
            : (preview?.semanticModel.levels[0]?.name ?? t('viewport.level'))}{' '}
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
          <ViewportScene data={workerState.data} preview={preview} />
        )}
      </Canvas>

      {viewportState === 'loading' && (
        <div
          role="status"
          aria-live="polite"
          data-testid="viewport-state-loading"
          className="pointer-events-none absolute inset-0 z-10 flex items-center justify-center p-6"
        >
          <div className="pointer-events-auto flex max-w-sm flex-col items-center gap-2 rounded-lg border border-border bg-card px-5 py-4 text-center shadow-sm">
            <Loader2 className="size-5 animate-spin text-primary" aria-hidden="true" />
            <p className="text-sm font-medium text-foreground">
              {t('viewport.states.loadingTitle')}
            </p>
            <p className="text-xs text-muted-foreground">
              {isWorkerLoading
                ? t('viewport.states.buildingGeometry')
                : t('viewport.states.loadingDesc')}
            </p>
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
              {errorDetail}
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
        <Button type="button" size="icon-sm" variant="ghost" aria-label={t('viewport.zoomOut')} onClick={() => setZoom(zoom - 25)}>−</Button>
        <span className="font-mono text-xs tabular-nums">{zoom}%</span>
        <Button type="button" size="icon-sm" variant="ghost" aria-label={t('viewport.zoomIn')} onClick={() => setZoom(zoom + 25)}>+</Button>
      </div>
    </div>
  );
}

function Coordinates() {
  const { t } = useTranslation();
  const coords = useViewportStore((s) => s.coords);
  return (
    <span className="font-mono tabular-nums" dir="ltr">
      {t('viewport.coords')} X: {coords.x.toFixed(0)} Y: {coords.y.toFixed(0)} Z: {coords.z.toFixed(0)}
    </span>
  );
}
