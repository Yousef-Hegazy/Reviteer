import { describe, expect, it } from 'vitest';
import * as THREE from 'three';
import { buildMergedOverlay, findRangeId, hitOffset } from '@/features/viewport-3d/components/pickRanges';

const ranges = [
  { id: 'a', start: 0, count: 4 },
  { id: 'empty', start: 4, count: 0 },
  { id: 'b', start: 4, count: 2 },
  { id: 'c', start: 6, count: 6 },
];

describe('findRangeId', () => {
  it('finds the owning range with binary search', () => {
    expect(findRangeId(ranges, 0)).toBe('a');
    expect(findRangeId(ranges, 3)).toBe('a');
    expect(findRangeId(ranges, 4)).toBe('b');
    expect(findRangeId(ranges, 11)).toBe('c');
  });
  it('returns null outside every range', () => {
    expect(findRangeId(ranges, -1)).toBeNull();
    expect(findRangeId(ranges, 12)).toBeNull();
    expect(findRangeId([], 0)).toBeNull();
  });
  it('scales to many ranges', () => {
    const many = Array.from({ length: 100000 }, (_, i) => ({ id: `r${i}`, start: i * 2, count: 2 }));
    expect(findRangeId(many, 99999 * 2 + 1)).toBe('r99999');
  });
});

describe('hitOffset', () => {
  it('maps faces to index offsets', () => {
    expect(hitOffset({ faceIndex: 2 }, false)).toBe(6);
    expect(hitOffset({ index: 8 }, true)).toBe(8);
    expect(hitOffset({}, true)).toBe(-1);
  });
});

describe('buildMergedOverlay', () => {
  it('merges ranges into one index buffer', () => {
    const g = new THREE.BufferGeometry();
    g.setAttribute('position', new THREE.BufferAttribute(new Float32Array(24), 3));
    g.setIndex(new THREE.BufferAttribute(new Uint32Array([0, 1, 2, 3, 4, 5, 6, 7]), 1));
    const merged = buildMergedOverlay(g, [{ id: 'x', start: 0, count: 2 }, { id: 'y', start: 4, count: 2 }]);
    expect(Array.from(merged.getIndex()!.array)).toEqual([0, 1, 4, 5]);
    expect(merged.getAttribute('position')).toBe(g.getAttribute('position'));
  });
});
