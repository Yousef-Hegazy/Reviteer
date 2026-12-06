import { describe, expect, it, vi } from 'vitest';
import type {
  ViewportCadBlock,
  ViewportCadEntity,
  ViewportOpeningElement,
  ViewportPreviewResponse,
  ViewportWallElement,
} from '@/shared/contracts/generated';
import { buildGeometry, type GeometryRequest } from './geometryBuilder';
import type { GeometryWorkerChunkRequest } from './geometryWorker';

const wall: ViewportWallElement = { id: 'w', levelId: 'l', start: { x: 0, y: 0 }, end: { x: 10, y: 0 }, thicknessMm: 2, heightMm: 10, sourceLayer: 'A-WALL' };
const opening: ViewportOpeningElement = { id: 'o', wallId: 'w', position: { x: 5, y: 0 }, widthMm: 4, heightMm: 4, sillHeightMm: 3 };
const request = (overrides: Partial<GeometryRequest> = {}): GeometryRequest => ({ id: 'job', entities: [], walls: [], openings: [], levels: [], ...overrides });

describe('geometry builder', () => {
  it('batches CAD segments by layer and closes polylines', () => {
    const entity: ViewportCadEntity = { id: 'e', layer: 'A', type: 'LWPOLYLINE', isClosed: true, points: [{ x: 1, y: 2, z: 3 }, { x: 4, y: 5, z: 6 }, { x: 7, y: 8, z: 9 }] };
    const result = buildGeometry(request({ entities: [entity, { ...entity, layer: 'B', isClosed: false }] }));
    expect(result.id).toBe('job');
    expect([...result.cad.A.positions.slice(0, 6)]).toEqual([1, 3, 2, 4, 6, 5]);
    expect([...result.cad.A.indices]).toEqual([0, 1, 2, 3, 4, 5]);
    expect(result.cad.B.indices.length).toBe(4);
  });
  it('grows typed buffers past their initial capacity without losing data', () => {
    const entities: ViewportCadEntity[] = Array.from({ length: 2000 }, (_, i) => ({
      id: `e${i}`, layer: 'A', type: 'LINE', isClosed: false, points: [{ x: i, y: 0, z: 0 }, { x: i, y: 10, z: 0 }],
    }));
    const batch = buildGeometry(request({ entities })).cad.A;
    expect(batch.positions).toBeInstanceOf(Float32Array);
    expect(batch.positions.length).toBe(2000 * 6);
    expect(batch.indices.length).toBe(2000 * 2);
    expect([...batch.positions.slice(-6)]).toEqual([1999, 0, 0, 1999, 0, 10]);
    expect(batch.ranges[1999]).toEqual({ id: 'e1999', start: 3998, count: 2 });
  });
  it('extrudes outward-facing triangles at the level elevation', () => {
    const result = buildGeometry(request({ walls: [wall], levels: [{ id: 'l', name: 'First', elevationMm: 20 }] })).walls['A-WALL'];
    expect(result.positions.length / 3).toBe(24);
    expect(result.indices.length).toBe(36);
    expect(Math.min(...Array.from(result.positions).filter((_, i) => i % 3 === 1))).toBe(20);
    const p = result.positions, [a,b,c] = result.indices;
    expect((p[b*3]-p[a*3]) * (p[c*3+1]-p[a*3+1]) - (p[b*3+1]-p[a*3+1]) * (p[c*3]-p[a*3])).toBeGreaterThan(0);
  });
  it('cuts an opening through the wall and creates its reveal', () => {
    const result = buildGeometry(request({ walls: [wall], openings: [opening] })).walls['A-WALL'];
    expect(result.indices.length).toBeGreaterThan(36);
    for (let i = 0; i < result.indices.length; i += 3) {
      const vertices = [...result.indices.slice(i, i + 3)].map(index => [...result.positions.slice(index * 3, index * 3 + 3)]);
      const center = vertices.reduce((sum, v) => sum.map((n, axis) => n + v[axis] / 3), [0, 0, 0]);
      expect(center[0] > 3 && center[0] < 7 && center[1] > 3 && center[1] < 7).toBe(false);
    }
  });
  it('groups 3D wall and column batches by sourceLayer for spotlighting', () => {
    const wallA: ViewportWallElement = { ...wall, id: 'w-a', sourceLayer: 'E-B-WALL' };
    const wallB: ViewportWallElement = { ...wall, id: 'w-b', sourceLayer: 'A-PARAPET' };
    const colA = { id: 'c-a', levelId: 'l', position: { x: 20, y: 20 }, widthMm: 400, depthMm: 400, heightMm: 3000, rotationDeg: 0, sourceLayer: 'S-COLM' };
    const colB = { ...colA, id: 'c-b', position: { x: 40, y: 40 }, sourceLayer: 'S-COLS-MISC' };
    const result = buildGeometry(request({ walls: [wallA, wallB], columns: [colA, colB] }));
    expect(Object.keys(result.walls)).toEqual(['E-B-WALL', 'A-PARAPET']);
    expect(result.walls['E-B-WALL'].ranges.map(r => r.id)).toEqual(['w-a']);
    expect(result.walls['A-PARAPET'].ranges.map(r => r.id)).toEqual(['w-b']);
    expect(Object.keys(result.columns)).toEqual(['S-COLM', 'S-COLS-MISC']);
    expect(result.columns['S-COLM'].ranges.map(r => r.id)).toEqual(['c-a']);
    expect(result.columns['S-COLS-MISC'].ranges.map(r => r.id)).toEqual(['c-b']);
  });
  it('tessellates circles and curved polyline segments', () => {
    const circle: ViewportCadEntity = { id: 'c', layer: 'A', type: 'CIRCLE', points: [{ x: 0, y: 0, z: 0 }], radiusMm: 5 };
    const curve: ViewportCadEntity = { id: 'p', layer: 'B', type: 'LWPOLYLINE', points: [{ x: 0, y: 0, z: 0 }, { x: 10, y: 0, z: 0 }], vertexBulges: [1] };
    const result = buildGeometry(request({ entities: [circle, curve] }));
    expect(result.cad.A.indices.length).toBe(72);
    expect(result.cad.B.indices.length).toBe(36);
    expect(Math.min(...Array.from(result.cad.B.positions).filter((_, i) => i % 3 === 2))).toBeCloseTo(-5);
  });
  it('expands INSERT block geometry with insert offset, basePoint, scale, and rotation onto insert layer', () => {
    const block: ViewportCadBlock = {
      name: 'col_gf',
      basePoint: { x: 100, y: 200, z: 0 },
      entities: [
        { id: 'c1', layer: 'INNER', type: 'LWPOLYLINE', isClosed: true, points: [{ x: 100, y: 200, z: 0 }, { x: 500, y: 200, z: 0 }, { x: 500, y: 400, z: 0 }, { x: 100, y: 400, z: 0 }] },
      ],
    };
    const insert: ViewportCadEntity = { id: 'ins-1', layer: 'COL', type: 'INSERT', blockName: 'col_gf', points: [{ x: 1000, y: 2000, z: 0 }], scale: { x: 1, y: 1, z: 1 }, rotationDeg: 0 };
    const result = buildGeometry(request({ entities: [insert], blocks: [block] }));
    expect(result.cad.COL.indices.length).toBe(8);
    expect(result.cad.COL.ranges).toEqual([{ id: 'ins-1', start: 0, count: 8 }]);
    expect(result.bounds).toEqual({ minX: 1000, maxX: 1400, minZ: 2000, maxZ: 2200 });
  });
  it('preserves nested INSERT transforms, IDs, and layer toggles from ViewportCadGraph', () => {
    const inner: ViewportCadBlock = {
      name: 'Inner',
      basePoint: { x: 0, y: 0, z: 0 },
      entities: [{ id: 'seg', layer: 'INNER-L', type: 'LINE', points: [{ x: 0, y: 0, z: 0 }, { x: 100, y: 0, z: 0 }] }],
    };
    const outer: ViewportCadBlock = {
      name: 'Outer',
      basePoint: { x: 10, y: 10, z: 0 },
      entities: [{ id: 'nested-ins', layer: 'OUTER-L', type: 'INSERT', blockName: 'inner', points: [{ x: 20, y: 10, z: 0 }], rotationDeg: 90, scale: { x: 2, y: 2, z: 1 } }],
    };
    const topInsert: ViewportCadEntity = {
      id: 'top-id',
      layer: 'A-FURN',
      type: 'INSERT',
      blockName: 'outer',
      points: [{ x: 1000, y: 2000, z: 0 }],
      rotationDeg: 0,
      scale: { x: 1, y: 1, z: 1 },
    };
    const result = buildGeometry(request({ entities: [topInsert], blocks: [outer, inner] }));
    expect(Object.keys(result.cad)).toEqual(['A-FURN']);
    expect(result.cad['A-FURN'].ranges).toEqual([{ id: 'top-id', start: 0, count: 2 }]);
    expect(Array.from(result.cad['A-FURN'].positions)).toEqual([1010, 0, 2000, 1010, 0, 2200]);
  });
  it('parses chunked raw JSON inside worker and builds 50,000-entity large drawing', async () => {
    vi.resetModules();
    let posted: unknown = null;
    let transferred: Transferable[] = [];
    const worker = {
      onmessage: (_event: MessageEvent<GeometryWorkerChunkRequest>) => { void _event; },
      postMessage: (value: unknown, options?: { transfer?: Transferable[] }) => {
        posted = value;
        transferred = options?.transfer ?? [];
      },
    };
    vi.stubGlobal('self', worker);
    try {
      await import('./geometryWorker');
      const entities: ViewportCadEntity[] = Array.from({ length: 50_000 }, (_, i) => ({
        id: `e-${i}`,
        layer: i % 2 === 0 ? 'A-WALL' : 'A-GRID',
        type: 'LINE',
        points: [{ x: i, y: 0, z: 0 }, { x: i + 1, y: 10, z: 0 }],
      }));
      const payload: ViewportPreviewResponse = {
        revision: 3,
        rawCadGraph: { layers: [], entities, blocks: [], textLabels: [] },
        semanticModel: { levels: [], walls: [], openings: [], floorSlabs: [], rooms: [], columns: [], roofs: [], shaftOpenings: [] },
      };
      const json = JSON.stringify(payload);
      const mid = Math.floor(json.length / 2);
      worker.onmessage({ data: { id: 'large-1', rawJsonChunks: [json.slice(0, mid), json.slice(mid)] } } as unknown as MessageEvent<GeometryWorkerChunkRequest>);
      const resp = posted as { id: string; cad: Record<string, { indices: Uint32Array; ranges: unknown[] }> };
      expect(resp.id).toBe('large-1');
      expect(resp.cad['A-WALL'].ranges).toHaveLength(25_000);
      expect(resp.cad['A-GRID'].ranges).toHaveLength(25_000);
      expect(transferred.length).toBe(4);
    } finally {
      vi.unstubAllGlobals();
    }
  });
  it('posts all buffers as transferables', async () => {
    vi.resetModules();
    let transferred: Transferable[] = [];
    const worker = { onmessage: (_event: MessageEvent<GeometryRequest>) => { void _event; }, postMessage: (_value: unknown, options: { transfer: Transferable[] }) => { transferred = options.transfer; } };
    vi.stubGlobal('self', worker);
    try {
      await import('./geometryWorker');
      worker.onmessage({ data: request({ walls: [wall], columns: [{ id: 'c', levelId: 'l', position: { x: 5, y: 5 }, widthMm: 2, depthMm: 2, heightMm: 10, rotationDeg: 0, sourceLayer: 'S-COLUMN' }] }) } as MessageEvent<GeometryRequest>);
      expect(transferred).toHaveLength(6);
      expect(transferred.every(buffer => buffer instanceof ArrayBuffer)).toBe(true);
    } finally { vi.unstubAllGlobals(); }
  });
  it('posts structured error payload when buildGeometry throws inside worker', async () => {
    vi.resetModules();
    let posted: unknown = null;
    const worker = { onmessage: (_event: MessageEvent<GeometryRequest>) => { void _event; }, postMessage: (value: unknown) => { posted = value; } };
    vi.stubGlobal('self', worker);
    try {
      await import('./geometryWorker');
      worker.onmessage({ data: { id: 'bad-req', entities: null } as unknown as GeometryRequest } as MessageEvent<GeometryRequest>);
      expect(posted).toEqual({ id: 'bad-req', error: expect.any(String) });
    } finally { vi.unstubAllGlobals(); }
  });
});

