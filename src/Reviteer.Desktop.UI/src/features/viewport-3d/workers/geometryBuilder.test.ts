import { describe, expect, it, vi } from 'vitest';
import type { CadEntity, OpeningElement, WallElement } from '@/shared/contracts/generated';
import { buildGeometry, type GeometryRequest } from './geometryBuilder';

const wall: WallElement = { id: 'w', levelId: 'l', start: { x: 0, y: 0 }, end: { x: 10, y: 0 }, thicknessMm: 2, heightMm: 10, heightSource: 'ProfileDefault', role: 'Interior' };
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
    const result = buildGeometry(request({ walls: [wall], levels: [{ id: 'l', name: 'First', elevationMm: 20 }] })).walls;
    expect(result.positions.length / 3).toBe(24);
    expect(result.indices.length).toBe(36);
    expect(Math.min(...Array.from(result.positions).filter((_, i) => i % 3 === 1))).toBe(20);
    const p = result.positions, [a,b,c] = result.indices;
    expect((p[b*3]-p[a*3]) * (p[c*3+1]-p[a*3+1]) - (p[b*3+1]-p[a*3+1]) * (p[c*3]-p[a*3])).toBeGreaterThan(0);
  });
  it('cuts an opening through the wall and creates its reveal', () => {
    const result = buildGeometry(request({ walls: [wall], openings: [opening] })).walls;
    expect(result.indices.length).toBeGreaterThan(36);
    for (let i = 0; i < result.indices.length; i += 3) {
      const vertices = [...result.indices.slice(i, i + 3)].map(index => [...result.positions.slice(index * 3, index * 3 + 3)]);
      const center = vertices.reduce((sum, v) => sum.map((n, axis) => n + v[axis] / 3), [0, 0, 0]);
      expect(center[0] > 3 && center[0] < 7 && center[1] > 3 && center[1] < 7).toBe(false);
    }
  });
  it('tessellates circles and curved polyline segments', () => {
    const circle: CadEntity = { id: 'c', layer: 'A', type: 'CIRCLE', points: [{ x: 0, y: 0, z: 0 }], radiusMm: 5 };
    const curve: CadEntity = { id: 'p', layer: 'B', type: 'LWPOLYLINE', points: [{ x: 0, y: 0, z: 0 }, { x: 10, y: 0, z: 0 }], vertexBulges: [1] };
    const result = buildGeometry(request({ entities: [circle, curve] }));
    expect(result.cad.A.indices.length).toBe(72);
    expect(result.cad.B.indices.length).toBe(36);
    expect(Math.min(...Array.from(result.cad.B.positions).filter((_, i) => i % 3 === 2))).toBeCloseTo(-5);
  });
  it('posts all buffers as transferables', async () => {
    let transferred: Transferable[] = [];
    const worker = { onmessage: (_event: MessageEvent<GeometryRequest>) => { void _event; }, postMessage: (_value: unknown, options: { transfer: Transferable[] }) => { transferred = options.transfer; } };
    vi.stubGlobal('self', worker);
    try {
      await import('./geometryWorker');
      worker.onmessage({ data: request({ walls: [wall] }) } as MessageEvent<GeometryRequest>);
      expect(transferred).toHaveLength(4);
      expect(transferred.every(buffer => buffer instanceof ArrayBuffer)).toBe(true);
    } finally { vi.unstubAllGlobals(); }
  });
});

