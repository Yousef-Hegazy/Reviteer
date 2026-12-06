import { useEffect, type RefObject } from 'react';
import { useThree } from '@react-three/fiber';
import * as THREE from 'three';
import { useViewportStore } from '@/features/viewport-3d/store/useViewportStore';
import { findRangeId, hitOffset } from '@/features/viewport-3d/components/pickRanges';
import type { GeometryRange } from '@/features/viewport-3d/workers/geometryBuilder';

export interface PickUserData { ranges: readonly GeometryRange[]; lines: boolean }

/**
 * Single rAF-throttled pointer picker. R3F's own onPointerMove would raycast the whole
 * model on every mouse event; here at most one raycast runs per animation frame, and the
 * store (coords/hover) is written once per frame, only when something changed.
 */
export function ViewportHoverController({ pickRoot }: { pickRoot: RefObject<THREE.Group | null> }) {
  const gl = useThree(s => s.gl);
  const get = useThree(s => s.get);
  useEffect(() => {
    const el = gl.domElement;
    const raycaster = new THREE.Raycaster();
    const ndc = new THREE.Vector2();
    let raf = 0;
    let last: { x: number; y: number } | null = null;
    let lastHover: string | null = null;

    const run = () => {
      raf = 0;
      const root = pickRoot.current;
      if (!last || !root) return;
      const camera = get().camera;
      const rect = el.getBoundingClientRect();
      if (rect.width <= 0 || rect.height <= 0) return;
      ndc.set(((last.x - rect.left) / rect.width) * 2 - 1, -((last.y - rect.top) / rect.height) * 2 + 1);
      raycaster.setFromCamera(ndc, camera);
      raycaster.params.Line.threshold = camera instanceof THREE.OrthographicCamera ? 4 / Math.max(camera.zoom, 1e-6) : 20;
      const hits = raycaster.intersectObjects(root.children, false);
      const store = useViewportStore.getState();
      if (hits.length === 0) {
        if (lastHover !== null) { lastHover = null; store.hover(null); }
        return;
      }
      const p = hits[0].point;
      store.setCoords(p.x, p.z, p.y);
      let hoverId: string | null = null;
      for (const hit of hits) {
        const pick = hit.object.userData.pick as PickUserData | undefined;
        if (!pick) continue;
        hoverId = findRangeId(pick.ranges, hitOffset(hit, pick.lines));
        break;
      }
      if (hoverId !== lastHover) {
        lastHover = hoverId;
        store.hover(hoverId);
      }
    };
    const onMove = (e: PointerEvent) => {
      last = { x: e.clientX, y: e.clientY };
      if (!raf) raf = requestAnimationFrame(run);
    };
    const onLeave = () => {
      last = null;
      if (raf) { cancelAnimationFrame(raf); raf = 0; }
      if (lastHover !== null) { lastHover = null; useViewportStore.getState().hover(null); }
    };
    el.addEventListener('pointermove', onMove);
    el.addEventListener('pointerleave', onLeave);
    return () => {
      el.removeEventListener('pointermove', onMove);
      el.removeEventListener('pointerleave', onLeave);
      if (raf) cancelAnimationFrame(raf);
    };
  }, [gl, get, pickRoot]);
  return null;
}
