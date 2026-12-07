import { useEffect, useRef, useState } from 'react';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import type { GeometryResponse } from '@/features/viewport-3d/workers/geometryBuilder';
import type { GeometryWorkerMessage } from '@/features/viewport-3d/workers/geometryWorker';
import type { useViewportModelQuery } from '@/features/viewport-3d/api/useViewportModelQuery';

export type WorkerState =
  | { status: 'idle'; requestId: null; data: null; error: null }
  | { status: 'loading'; requestId: string; data: null; error: null }
  | { status: 'ready'; requestId: string; data: GeometryResponse; error: null }
  | { status: 'error'; requestId: string; data: null; error: string };

export const IDLE_WORKER_STATE: WorkerState = {
  status: 'idle',
  requestId: null,
  data: null,
  error: null,
};

export function hasRenderableGeometry(geometry: GeometryResponse): boolean {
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

type PreviewData = ReturnType<typeof useViewportModelQuery>['data'];

/** Runs geometry building in a Web Worker (NFR-01) and exposes its lifecycle state. */
export function useGeometryWorker(preview: PreviewData, isQueryError: boolean, previewCancelled: boolean) {
  const [workerState, setWorkerState] = useState<WorkerState>(IDLE_WORKER_STATE);
  const [workerRetry, setWorkerRetry] = useState(0);
  const workerSeqRef = useRef(0);
  const activeWorkerRef = useRef<Worker | null>(null);

  useEffect(() => {
    if (!preview || isQueryError || previewCancelled) {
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
  }, [preview, previewCancelled, isQueryError, workerRetry]);

  const retry = () => setWorkerRetry((count) => count + 1);

  const cancelWorker = () => {
    workerSeqRef.current += 1;
    if (activeWorkerRef.current) {
      activeWorkerRef.current.terminate();
      activeWorkerRef.current = null;
    }
    setWorkerState(IDLE_WORKER_STATE);
  };

  return { workerState, retry, cancelWorker };
}
