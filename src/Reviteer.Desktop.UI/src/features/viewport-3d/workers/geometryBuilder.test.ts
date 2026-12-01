import { describe, expect, it, vi } from 'vitest';
import type { CadBlock, CadEntity, OpeningElement, WallElement } from '@/shared/contracts/generated';
import { buildGeometry, type GeometryRequest } from './geometryBuilder';

const wall: WallElement = { id: 'w', levelId: 'l', start: { x: 0, y: 0 }, end: { x: 10, y: 0 }, thicknessMm: 2, heightMm: 10, heightSource: 'ProfileDefault', role: 'Interior', sourceLayer: 'A-WALL' };
const opening: OpeningElement = { id: 'o', wallId: 'w', kind: 'Window', position: { x: 5, y: 0 }, widthMm: 4, heightMm: 4, sillHeightMm: 3, heightSource: 'ProfileDefault', usage: 'Standard' };
const request = (overrides: Partial<GeometryRequest> = {}): GeometryRequest => ({ id: 'job', entities: [], walls: [], openings: [], levels: [], ...overrides });

describe('geometry builder', () => {
  it('batches CAD segments by layer and closes polylines', () => {
    const entity: CadEntity = { id: 'e', layer: 'A', type: 'LWPOLYLINE', isClosed: true, points: [{ x: 1, y: 2, z: 3 }, { x: 4, y: 5, z: 6 }, { x: 7, y: 8, z: 9 }] };
    const result = buildGeometry(request({ entities: [entity, { ...entity, layer: 'B', isClosed: false }] }));
    expect(result.id).toBe('job');
    expect([...result.cad.A.positions.slice(0, 6)]).toEqual([1, 3, 2, 4, 6, 5]);
    expect([...result.cad.A.indices]).toEqual([0, 1, 2, 3, 4, 5]);
    expect(result.cad.B.indices.length).toBe(4);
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
    const wallA: WallElement = { ...wall, id: 'w-a', sourceLayer: 'E-B-WALL' };
    const wallB: WallElement = { ...wall, id: 'w-b', sourceLayer: 'A-PARAPET' };
    const colA = { id: 'c-a', levelId: 'l', position: { x: 20, y: 20 }, shape: 'Rectangular' as const, widthMm: 400, depthMm: 400, heightMm: 3000, rotationDeg: 0, heightSource: 'ProfileDefault' as const, sourceLayer: 'S-COLM' };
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
    const circle: CadEntity = { id: 'c', layer: 'A', type: 'CIRCLE', points: [{ x: 0, y: 0, z: 0 }], radiusMm: 5 };
    const curve: CadEntity = { id: 'p', layer: 'B', type: 'LWPOLYLINE', points: [{ x: 0, y: 0, z: 0 }, { x: 10, y: 0, z: 0 }], vertexBulges: [1] };
    const result = buildGeometry(request({ entities: [circle, curve] }));
    expect(result.cad.A.indices.length).toBe(72);
    expect(result.cad.B.indices.length).toBe(36);
    expect(Math.min(...Array.from(result.cad.B.positions).filter((_, i) => i % 3 === 2))).toBeCloseTo(-5);
  });
  it('expands INSERT block geometry with insert offset, basePoint, scale, and rotation onto insert layer', () => {
    const block: CadBlock = {
      name: 'col_gf',
      basePoint: { x: 100, y: 200, z: 0 },
      attributes: [],
      entities: [
        { id: 'c1', layer: 'INNER', type: 'LWPOLYLINE', isClosed: true, points: [{ x: 100, y: 200, z: 0 }, { x: 500, y: 200, z: 0 }, { x: 500, y: 400, z: 0 }, { x: 100, y: 400, z: 0 }] },
      ],
    };
    const insert: CadEntity = { id: 'ins-1', layer: 'COL', type: 'INSERT', blockName: 'col_gf', points: [{ x: 1000, y: 2000, z: 0 }], scale: { x: 1, y: 1, z: 1 }, rotationDeg: 0 };
    const result = buildGeometry(request({ entities: [insert], blocks: [block] }));
    expect(result.cad.COL.indices.length).toBe(8);
    expect(result.cad.COL.ranges).toEqual([{ id: 'ins-1', start: 0, count: 8 }]);
    expect(result.bounds).toEqual({ minX: 1000, maxX: 1400, minZ: 2000, maxZ: 2200 });
  });
  it('posts all buffers as transferables', async () => {
    let transferred: Transferable[] = [];
    const worker = { onmessage: (_event: MessageEvent<GeometryRequest>) => { void _event; }, postMessage: (_value: unknown, options: { transfer: Transferable[] }) => { transferred = options.transfer; } };
    vi.stubGlobal('self', worker);
    try {
      await import('./geometryWorker');
      worker.onmessage({ data: request({ walls: [wall], columns: [{ id: 'c', levelId: 'l', position: { x: 5, y: 5 }, shape: 'Rectangular', widthMm: 2, depthMm: 2, heightMm: 10, rotationDeg: 0, heightSource: 'ProfileDefault', sourceLayer: 'S-COLUMN' }] }) } as MessageEvent<GeometryRequest>);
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

