import { act, render } from '@testing-library/react';
import * as THREE from 'three';
import { describe, expect, it } from 'vitest';
import {
  MAX_RENDERED_LABELS,
  ViewportLabelsOverlay,
  type LabelCameraProjector,
} from '@/features/viewport-3d/components/ViewportLabelsOverlay';
import type { ViewportTextLabel } from '@/shared/contracts/generated';

const label = (i: number, x: number): ViewportTextLabel => ({
  id: `l${i}`, sourceEntityId: `l${i}`, layer: 'T', sourceKind: 'TEXT', text: `t${i}`,
  position: { x, y: 0, z: 0 }, rotationDeg: 0, heightMm: 250,
  horizontalAlignment: 'Left', verticalAlignment: 'Baseline', disposition: 'ReferenceOnly',
});

describe('ViewportLabelsOverlay culling', () => {
  it('keeps labels out of the tab order', () => {
    const ref = { current: null as LabelCameraProjector | null };
    const { getAllByRole } = render(
      <ViewportLabelsOverlay labels={[label(0, 0), label(1, 10)]} bounds={{ minX: 0, maxX: 10, minZ: 0, maxZ: 1 }} projectorRef={ref} />,
    );
    for (const b of getAllByRole('button')) expect(b).toHaveAttribute('tabindex', '-1');
  });

  it('mounts only on-screen labels, capped, for very large drawings', async () => {
    const total = MAX_RENDERED_LABELS * 20;
    const labels = Array.from({ length: total }, (_, i) => label(i, i * 10));
    const ref = { current: null as LabelCameraProjector | null };
    const { container } = render(
      <ViewportLabelsOverlay labels={labels} bounds={{ minX: 0, maxX: total * 10, minZ: 0, maxZ: 1 }} projectorRef={ref} />,
    );
    const camera = new THREE.OrthographicCamera(-500, 500, 500, -500, 0.1, 1e6);
    camera.position.set(0, 100, 0);
    camera.up.set(0, 0, -1);
    camera.lookAt(0, 0, 0);
    camera.zoom = 1;
    camera.updateProjectionMatrix();
    camera.updateMatrixWorld();
    await act(async () => {
      ref.current?.(camera, 1000, 1000);
      await new Promise((r) => requestAnimationFrame(() => r(null)));
    });
    const mounted = container.querySelectorAll('button').length;
    expect(mounted).toBeGreaterThan(0);
    expect(mounted).toBeLessThanOrEqual(MAX_RENDERED_LABELS);
    expect(mounted).toBeLessThan(total);
  });
});
