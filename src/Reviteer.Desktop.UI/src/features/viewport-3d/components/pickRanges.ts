import * as THREE from 'three';
import type { GeometryRange } from '@/features/viewport-3d/workers/geometryBuilder';

/**
 * Binary-search the range owning an index-buffer offset. Ranges are appended in ascending
 * `start` order by the geometry builder; zero-count ranges are skipped naturally.
 */
export function findRangeId(ranges: readonly GeometryRange[], offset: number): string | null {
  if (offset < 0) return null;
  let lo = 0, hi = ranges.length - 1, found = -1;
  while (lo <= hi) {
    const mid = (lo + hi) >> 1;
    if (ranges[mid].start <= offset) { found = mid; lo = mid + 1; } else hi = mid - 1;
  }
  if (found < 0) return null;
  const r = ranges[found];
  return offset < r.start + r.count ? r.id : null;
}

/** Index-buffer offset of a raycast hit (line segments report `index`, meshes `faceIndex`). */
export function hitOffset(hit: { index?: number; faceIndex?: number | null }, lines: boolean): number {
  return lines ? (hit.index ?? -1) : (hit.faceIndex ?? -1) * 3;
}

/** One merged overlay geometry sharing the source positions: a single draw call for N ranges. */
export function buildMergedOverlay(source: THREE.BufferGeometry, ranges: readonly GeometryRange[]): THREE.BufferGeometry {
  const srcIndex = source.getIndex();
  const g = new THREE.BufferGeometry();
  g.setAttribute('position', source.getAttribute('position'));
  if (!srcIndex) return g;
  let total = 0;
  for (const r of ranges) total += r.count;
  const merged = new Uint32Array(total);
  let at = 0;
  for (const r of ranges) {
    merged.set((srcIndex.array as Uint32Array).subarray(r.start, r.start + r.count), at);
    at += r.count;
  }
  g.setIndex(new THREE.BufferAttribute(merged, 1));
  return g;
}
