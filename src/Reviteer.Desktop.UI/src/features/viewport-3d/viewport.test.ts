import { beforeEach, describe, expect, it, vi } from 'vitest';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, renderHook, waitFor } from '@testing-library/react';
import { createElement, type ReactNode } from 'react';
import { useViewportStore } from '@/features/viewport-3d/store/useViewportStore';
import { useShellStore } from '@/shared/stores/useShellStore';
import { previewFixture } from '@/features/viewport-3d/api/previewFixture';
import {
  loadViewportModel,
  PREVIEW_CHUNK_BYTES,
  PREVIEW_IPC_TIMEOUT_MS,
  useViewportModelQuery,
} from '@/features/viewport-3d/api/useViewportModelQuery';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import { photinoBridge } from '@/shared/bridge/photinoBridge';
import { buildGeometry } from '@/features/viewport-3d/workers/geometryBuilder';

beforeEach(() => {
  useViewportStore.setState({hiddenLayers: [], grid: true, xref: true, selected: null, hovered: null, highlights: {}, fitVersion: 0, zoom: 100});
  vi.restoreAllMocks();
});
describe('viewport state', () => {
  it('toggles individual layers, grid and xrefs independently', () => {
    const state = useViewportStore.getState();
    state.toggleLayer('A-WALL'); state.toggleGrid(); state.toggleXref();
    expect(useViewportStore.getState()).toMatchObject({hiddenLayers: ['A-WALL'], grid: false, xref: false});
    state.toggleLayer('A-WALL');
    expect(useViewportStore.getState().hiddenLayers).toEqual([]);
  });
  it('tracks selection, hover, ambiguous layers and each diagnostic state', () => {
    const state = useViewportStore.getState();
    state.select('w1'); state.hover('w2');
    state.setAmbiguousLayers(['HH', '4']);
    for (const status of ['green', 'amber', 'red'] as const) {
      state.setHighlight('w1', status);
      expect(useViewportStore.getState().highlights.w1).toBe(status);
    }
    expect(useViewportStore.getState()).toMatchObject({selected: 'w1', hovered: 'w2', ambiguousLayers: ['HH', '4']});
    state.replaceHighlights({ w3: 'amber' });
    expect(useViewportStore.getState().highlights).toEqual({ w3: 'amber' });
    state.clearPreviewState();
    expect(useViewportStore.getState()).toMatchObject({ selected: null, hovered: null, ambiguousLayers: [], highlights: {} });
  });
  it('switches projection and resets zoom on fit', () => {
    useShellStore.getState().setCameraMode('2d');
    expect(useShellStore.getState().cameraMode).toBe('2d');
    useShellStore.getState().setCameraMode('3d');
    expect(useShellStore.getState().cameraMode).toBe('3d');
    useViewportStore.getState().setZoom(200); useViewportStore.getState().fit();
    expect(useViewportStore.getState()).toMatchObject({zoom: 100, fitVersion: 1});
  });
});
describe('viewport preview', () => {
  it('uses deterministic fixture when the host method is unavailable', async () => {
    vi.spyOn(photinoBridge, 'invoke').mockRejectedValue(new Error('unknown method'));
    expect(await loadViewportModel()).toBe(previewFixture);
  });
  it('propagates failures from the native host', async () => {
    const previous = window.external.sendMessage;
    window.external.sendMessage = vi.fn();
    vi.spyOn(photinoBridge, 'invoke').mockRejectedValue(new Error('host failed'));
    try { await expect(loadViewportModel()).rejects.toThrow('host failed'); }
    finally { window.external.sendMessage = previous; }
  });
  it('uses named 15s preview deadline and accepts a host preview when available', async () => {
    expect(PREVIEW_IPC_TIMEOUT_MS).toBe(15_000);
    vi.spyOn(photinoBridge, 'invoke').mockResolvedValue(previewFixture);
    expect(await loadViewportModel()).toBe(previewFixture);
    expect(photinoBridge.invoke).toHaveBeenCalledWith(
      'conversion.getPreview',
      { allowChunked: true, maxChunkBytes: PREVIEW_CHUNK_BYTES },
      PREVIEW_IPC_TIMEOUT_MS,
      undefined,
    );
  });
  it('assembles chunked large previews, reports progress, and cancels cleanly on abort', async () => {
    const json = JSON.stringify({ revision: 9, rawCadGraph: previewFixture.rawCadGraph, semanticModel: previewFixture.semanticModel });
    const mid = Math.floor(json.length / 2);
    const invokeSpy = vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
      if (method === 'conversion.getPreview') {
        return {
          revision: 9,
          chunkIndex: 0,
          totalChunks: 2,
          totalChars: json.length,
          chunkData: json.slice(0, mid),
          layers: ['A-WALL', 'S-GRID'],
          levelName: 'Level 01 Ground',
        };
      }
      if (method === 'conversion.getPreviewChunk') {
        return {
          revision: 9,
          chunkIndex: 1,
          totalChunks: 2,
          totalChars: json.length,
          chunkData: json.slice(mid),
        };
      }
      return true;
    });
    const progress: Array<[number, number]> = [];
    const loaded = await loadViewportModel(false, {
      expectedRevision: 9,
      onProgress: (l, t) => progress.push([l, t]),
    });
    expect(progress).toEqual([[1, 2], [2, 2]]);
    expect(loaded?.rawJsonChunks).toEqual([json.slice(0, mid), json.slice(mid)]);
    expect(loaded?.layers).toEqual(['A-WALL', 'S-GRID']);
    expect(loaded?.levelName).toBe('Level 01 Ground');
    expect(invokeSpy).toHaveBeenCalledWith('conversion.getPreviewChunk', { revision: 9, chunkIndex: 1 }, PREVIEW_IPC_TIMEOUT_MS, undefined);

    const controller = new AbortController();
    vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
      if (method === 'conversion.getPreview') {
        controller.abort();
        return { revision: 10, chunkIndex: 0, totalChunks: 3, totalChars: 100, chunkData: '{}' };
      }
      return true;
    });
    await expect(loadViewportModel(false, { signal: controller.signal })).rejects.toThrow();
  });
  it('discards stale preview responses when validationRevision advances in flight', async () => {
    const previous = window.external.sendMessage;
    window.external.sendMessage = vi.fn();
    let resolveStale!: (value: typeof previewFixture) => void;
    vi.spyOn(photinoBridge, 'invoke').mockImplementationOnce(
      () => new Promise((resolve) => { resolveStale = resolve; }),
    );
    useProjectImportStore.setState({ files: [], validatedInputKey: null, validationRevision: 0, jobStatus: 'idle', error: null });
    const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const wrapper = ({ children }: { children: ReactNode }) => createElement(QueryClientProvider, { client }, children);
    try {
      const { result } = renderHook(() => useViewportModelQuery(), { wrapper });
      await waitFor(() => expect(result.current.isFetching).toBe(true));

      act(() => {
        useProjectImportStore.getState().startValidation('next-key');
      });

      await act(async () => {
        resolveStale(previewFixture);
      });

      expect(result.current.data).toBeUndefined();
      expect(client.getQueryData(['viewport', 'preview'])).toBeUndefined();
    } finally {
      window.external.sendMessage = previous;
    }
  });
  it('builds transferable batches with selectable element ranges', () => {
    const {rawCadGraph: graph, semanticModel: model} = previewFixture;
    const output = buildGeometry({id: 'villa', entities: graph.entities, walls: model.walls, openings: model.openings, levels: model.levels, rooms: model.rooms, columns: model.columns, slabs: model.floorSlabs});
    expect(output.walls['A-WALL'].positions).toBeInstanceOf(Float32Array);
    expect(output.walls['A-WALL'].ranges.some(r => r.id === 'w1' && r.count > 0)).toBe(true);
    expect(output.columns['S-COLUMN'].ranges.some(r => r.id === 'column-1' && r.count > 0)).toBe(true);
    expect(output.cad['A-OPENING'].ranges.some(r => r.id === 'door-1')).toBe(true);
    expect(output.cad['XREF::xref'].positions.buffer).toBeInstanceOf(ArrayBuffer);
  });
  it('renders slab inner loops, roofs, and shaft openings on distinct batches', () => {
    const {rawCadGraph: graph, semanticModel: model} = previewFixture;
    const output = buildGeometry({
      id: 'villa-roof-shaft',
      entities: graph.entities,
      walls: model.walls,
      openings: model.openings,
      levels: model.levels,
      slabs: [{
        id: 'slab-1',
        levelId: 'level-1',
        boundary: [{x: 0, y: 0}, {x: 8000, y: 0}, {x: 8000, y: 8000}, {x: 0, y: 8000}],
        thicknessMm: 200,
        heightOffsetMm: 0,
        innerBoundaries: [[{x: 2000, y: 2000}, {x: 3500, y: 2000}, {x: 3500, y: 3500}, {x: 2000, y: 3500}]],
      }],
      roofs: [{
        id: 'roof-1',
        levelId: 'level-1',
        boundary: [{x: 0, y: 0}, {x: 8000, y: 0}, {x: 8000, y: 8000}, {x: 0, y: 8000}],
        thicknessMm: 250,
        slopePercent: 2,
        heightOffsetMm: 3500,
        innerBoundaries: [],
        hasConfirmedSlope: true,
      }],
      shaftOpenings: [{
        id: 'shaft-1',
        levelId: 'level-1',
        boundary: [{x: 2000, y: 2000}, {x: 3500, y: 2000}, {x: 3500, y: 3500}, {x: 2000, y: 3500}],
        heightMm: 7000,
      }],
    });
    expect(output.cad['A-SLAB'].ranges.some(r => r.id === 'slab-1-hole')).toBe(true);
    expect(output.cad['A-ROOF'].ranges.some(r => r.id === 'roof-1')).toBe(true);
    expect(output.cad['A-SHFT'].ranges.some(r => r.id === 'shaft-1')).toBe(true);
  });
});
