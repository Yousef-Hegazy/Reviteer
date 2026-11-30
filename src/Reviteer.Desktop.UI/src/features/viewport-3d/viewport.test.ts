import { beforeEach, describe, expect, it, vi } from 'vitest';
import { useViewportStore } from '@/features/viewport-3d/store/useViewportStore';
import { useShellStore } from '@/shared/stores/useShellStore';
import { previewFixture } from '@/features/viewport-3d/api/previewFixture';
import { loadViewportModel } from '@/features/viewport-3d/api/useViewportModelQuery';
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
  it('accepts a host preview when available', async () => {
    vi.spyOn(photinoBridge, 'invoke').mockResolvedValue(previewFixture);
    expect(await loadViewportModel()).toBe(previewFixture);
    expect(photinoBridge.invoke).toHaveBeenCalledWith('conversion.getPreview', undefined, 3000);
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
});
