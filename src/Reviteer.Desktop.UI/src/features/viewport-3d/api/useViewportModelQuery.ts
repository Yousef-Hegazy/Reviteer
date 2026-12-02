import { CancelledError, useQuery } from '@tanstack/react-query';
import { usePreflightValidationState } from '@/features/preflight-exceptions/api/usePreflightExceptions';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import { previewFixture, type ViewportPreview } from '@/features/viewport-3d/api/previewFixture';
import { useViewportStore } from '@/features/viewport-3d/store/useViewportStore';
import { isNativeHost, photinoBridge } from '@/shared/bridge/photinoBridge';
import type {
  GetConversionPreviewRequest,
  ViewportPreviewChunkResponse,
} from '@/shared/contracts/generated';

export const VIEWPORT_PREVIEW_QUERY_KEY = ['viewport', 'preview'] as const;
export const PREVIEW_IPC_TIMEOUT_MS = 15_000;
export const PREVIEW_CHUNK_BYTES = 512 * 1024;

export interface LoadViewportModelOptions {
  readonly expectedRevision?: number | null;
  readonly signal?: AbortSignal;
  readonly onProgress?: (loaded: number, total: number) => void;
  readonly isStale?: () => boolean;
}

export function getViewportPreviewQueryKey(
  inputKey: string | null,
  validationRevision: number,
) {
  if (!inputKey && validationRevision === 0) {
    return VIEWPORT_PREVIEW_QUERY_KEY;
  }
  return [...VIEWPORT_PREVIEW_QUERY_KEY, inputKey ?? 'empty', validationRevision] as const;
}

function isChunkedPreviewResponse(
  value: ViewportPreview | ViewportPreviewChunkResponse | null | undefined,
): value is ViewportPreviewChunkResponse {
  return Boolean(
    value &&
      typeof value === 'object' &&
      'chunkData' in value &&
      typeof value.chunkData === 'string' &&
      'totalChunks' in value &&
      typeof value.totalChunks === 'number',
  );
}

function isAbortError(error: unknown): boolean {
  return error instanceof Error && error.name === 'AbortError';
}

export async function loadViewportModel(
  allowBrowserFixture = true,
  options?: LoadViewportModelOptions,
): Promise<ViewportPreview | null> {
  const signal = options?.signal;
  if (signal?.aborted) {
    throw new CancelledError();
  }

  const requestPayload: GetConversionPreviewRequest = {
    allowChunked: true,
    maxChunkBytes: PREVIEW_CHUNK_BYTES,
    ...(options?.expectedRevision !== undefined && options.expectedRevision !== null
      ? { expectedRevision: options.expectedRevision }
      : {}),
  };

  try {
    const first = await photinoBridge.invoke<ViewportPreview | ViewportPreviewChunkResponse | null>(
      'conversion.getPreview',
      requestPayload,
      PREVIEW_IPC_TIMEOUT_MS,
      signal,
    );

    if (signal?.aborted) {
      throw new CancelledError();
    }

    if (isChunkedPreviewResponse(first)) {
      const chunks: string[] = [first.chunkData];
      options?.onProgress?.(1, first.totalChunks);

      for (let chunkIndex = 1; chunkIndex < first.totalChunks; chunkIndex += 1) {
        if (signal?.aborted || options?.isStale?.()) {
          void photinoBridge
            .invoke('conversion.cancelPreview', { revision: first.revision }, PREVIEW_IPC_TIMEOUT_MS)
            .catch(() => {});
          throw new CancelledError();
        }

        const next = await photinoBridge.invoke<ViewportPreviewChunkResponse>(
          'conversion.getPreviewChunk',
          { revision: first.revision, chunkIndex },
          PREVIEW_IPC_TIMEOUT_MS,
          signal,
        );
        if (signal?.aborted || options?.isStale?.()) {
          void photinoBridge
            .invoke('conversion.cancelPreview', { revision: first.revision }, PREVIEW_IPC_TIMEOUT_MS)
            .catch(() => {});
          throw new CancelledError();
        }
        chunks.push(next.chunkData);
        options?.onProgress?.(chunkIndex + 1, first.totalChunks);
      }

      if (signal?.aborted) {
        throw new CancelledError();
      }

      const layers = first.layers ?? [];
      return {
        revision: first.revision,
        rawCadGraph: {
          layers: layers.map((name) => ({ name, colorIndex: 7, isVisible: true })),
          entities: [],
          blocks: [],
          textLabels: [],
        },
        semanticModel: {
          levels: first.levelName
            ? [{ id: 'level-1', name: first.levelName, elevationMm: 0 }]
            : [],
          walls: [],
          openings: [],
          floorSlabs: [],
          rooms: [],
          columns: [],
          roofs: [],
          shaftOpenings: [],
        },
        rawJsonChunks: chunks,
        layers,
        levelName: first.levelName ?? null,
      };
    }

    if (first?.rawCadGraph && first.semanticModel) {
      return first;
    }
  } catch (error) {
    if (error instanceof CancelledError || isAbortError(error)) {
      throw new CancelledError();
    }
    if (isNativeHost()) throw error;
  }

  return isNativeHost() || !allowBrowserFixture ? null : previewFixture;
}

export function useViewportModelQuery() {
  const { inputKey, validationRevision, canFetch } = usePreflightValidationState();
  return useQuery({
    queryKey: getViewportPreviewQueryKey(inputKey, validationRevision),
    queryFn: async ({ signal }) => {
      const { files, validationRevision: rev, importRevision: impRev, hostPreviewRevision } =
        useProjectImportStore.getState();
      const viewportStore = useViewportStore.getState();
      viewportStore.setPreviewCancelled(false);
      viewportStore.setPreviewProgress(null);

      try {
        const isStale = () => {
          const current = useProjectImportStore.getState();
          return current.validationRevision !== rev || current.importRevision !== impRev;
        };
        const preview = await loadViewportModel(files.length === 0 && rev === 0 && impRev === 0, {
          expectedRevision: hostPreviewRevision,
          signal,
          isStale,
          onProgress: (loaded, total) => {
            if (!signal?.aborted && !isStale()) {
              useViewportStore.getState().setPreviewProgress({ loaded, total });
            }
          },
        });
        const latest = useProjectImportStore.getState();
        if (
          signal?.aborted ||
          latest.validationRevision !== rev ||
          latest.importRevision !== impRev ||
          (latest.hostPreviewRevision !== null &&
            preview?.revision !== undefined &&
            preview.revision < latest.hostPreviewRevision)
        ) {
          throw new CancelledError();
        }
        return preview;
      } finally {
        const current = useProjectImportStore.getState();
        if (current.validationRevision === rev && current.importRevision === impRev) {
          useViewportStore.getState().setPreviewProgress(null);
        }
      }
    },
    enabled: canFetch,
    staleTime: Infinity,
  });
}
