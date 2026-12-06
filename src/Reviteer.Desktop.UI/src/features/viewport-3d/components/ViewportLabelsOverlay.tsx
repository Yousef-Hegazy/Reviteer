import { useEffect, useLayoutEffect, useMemo, useRef, useState, type MutableRefObject } from 'react';
import * as THREE from 'three';
import { useViewportStore } from '@/features/viewport-3d/store/useViewportStore';
import type { ViewportTextLabel } from '@/shared/contracts/generated';
import { cn } from '@/shared/ui/cn';

export type LabelCameraProjector = (camera: THREE.Camera, width: number, height: number) => void;

interface ViewportLabelsOverlayProps {
  labels: readonly ViewportTextLabel[];
  bounds: { minX: number; maxX: number; minZ: number; maxZ: number };
  projectorRef: MutableRefObject<LabelCameraProjector | null>;
}

const TEMP_VEC = new THREE.Vector3();
/** Above this many labels only the on-screen ones (capped) are mounted as DOM nodes. */
export const MAX_RENDERED_LABELS = 300;

function getTranslation(hAlign: string, vAlign: string): string {
  const tx =
    hAlign === 'Center' || hAlign === 'Middle' || hAlign === 'Aligned' || hAlign === 'Fit'
      ? '-50%'
      : hAlign === 'Right'
        ? '-100%'
        : '0%';
  const ty =
    vAlign === 'Top'
      ? '0%'
      : vAlign === 'Middle'
        ? '-50%'
        : '-90%';
  return `translate(${tx}, ${ty})`;
}

export function ViewportLabelsOverlay({
  labels,
  bounds,
  projectorRef,
}: ViewportLabelsOverlayProps) {
  const hiddenLayers = useViewportStore((s) => s.hiddenLayers);
  const xref = useViewportStore((s) => s.xref);
  const selected = useViewportStore((s) => s.selected);
  const select = useViewportStore((s) => s.select);
  const itemRefs = useRef(new Map<string, HTMLButtonElement>());
  const lastCameraRef = useRef<{ camera: THREE.Camera; width: number; height: number } | null>(null);

  const visibleLabels = useMemo(() => {
    const hiddenSet = new Set(hiddenLayers.map((l) => l.toLowerCase()));
    return labels.filter((label) => {
      if (!label.text || !label.text.trim()) return false;
      if (label.disposition === 'Ignore') return false;
      if (hiddenSet.has(label.layer.toLowerCase())) return false;
      if (label.xrefPath && !xref) return false;
      return true;
    });
  }, [labels, hiddenLayers, xref]);

  const culling = visibleLabels.length > MAX_RENDERED_LABELS;
  const [windowIds, setWindowIds] = useState<ReadonlySet<string> | null>(null);
  const windowKeyRef = useRef('');

  useEffect(() => {
    windowKeyRef.current = '';
    setWindowIds(null);
  }, [visibleLabels]);

  useEffect(() => {
    let raf = 0;
    const place = (camera: THREE.OrthographicCamera, width: number, height: number) => {
      const pixelsPerMm = camera.zoom;
      const onScreen: string[] = [];
      for (const label of visibleLabels) {
        TEMP_VEC.set(label.position.x, 0, label.position.y).project(camera);
        const sx = (TEMP_VEC.x * 0.5 + 0.5) * width;
        const sy = (-TEMP_VEC.y * 0.5 + 0.5) * height;
        const inView = !(sx < -120 || sx > width + 120 || sy < -60 || sy > height + 60);
        if (culling) {
          if (inView && onScreen.length < MAX_RENDERED_LABELS) onScreen.push(label.id);
          else if (!inView) continue;
        }
        const el = itemRefs.current.get(label.id);
        if (!el) continue;
        if (!inView) {
          el.style.display = 'none';
          continue;
        }
        const fontPx = Math.max(10, Math.min(24, (label.heightMm || 250) * pixelsPerMm));
        el.style.display = 'inline-flex';
        el.style.left = `${sx.toFixed(1)}px`;
        el.style.top = `${sy.toFixed(1)}px`;
        el.style.fontSize = `${fontPx.toFixed(1)}px`;
      }
      if (culling) {
        const key = onScreen.join('|');
        if (key !== windowKeyRef.current) {
          windowKeyRef.current = key;
          setWindowIds(new Set(onScreen));
        }
      }
    };

    const projectAll = (camera: THREE.Camera, width: number, height: number) => {
      lastCameraRef.current = { camera, width, height };
      if (!(camera instanceof THREE.OrthographicCamera) || width <= 0 || height <= 0) {
        return;
      }
      if (!culling) {
        place(camera, width, height);
        return;
      }
      // Large drawings: coalesce camera events to one projection pass per frame.
      if (raf) return;
      raf = requestAnimationFrame(() => {
        raf = 0;
        const last = lastCameraRef.current;
        if (last && last.camera instanceof THREE.OrthographicCamera) place(last.camera, last.width, last.height);
      });
    };

    projectorRef.current = projectAll;
    if (lastCameraRef.current) {
      projectAll(lastCameraRef.current.camera, lastCameraRef.current.width, lastCameraRef.current.height);
    }

    return () => {
      if (raf) cancelAnimationFrame(raf);
      if (projectorRef.current === projectAll) {
        projectorRef.current = null;
      }
    };
  }, [visibleLabels, projectorRef, culling]);

  // Newly mounted (culled-in) labels need their projected position immediately.
  useLayoutEffect(() => {
    const last = lastCameraRef.current;
    if (culling && windowIds && last) projectorRef.current?.(last.camera, last.width, last.height);
  }, [culling, windowIds, projectorRef]);

  const renderedLabels = useMemo(
    () => (culling ? visibleLabels.filter((l) => windowIds?.has(l.id)) : visibleLabels),
    [culling, visibleLabels, windowIds],
  );

  if (visibleLabels.length === 0) {
    return null;
  }

  const spanX = Math.max(1, bounds.maxX - bounds.minX);
  const spanZ = Math.max(1, bounds.maxZ - bounds.minZ);

  return (
    <div
      data-testid="viewport-labels-overlay"
      className="pointer-events-none absolute inset-0 z-[5] overflow-hidden select-none"
    >
      {renderedLabels.map((label) => {
        const isSelected = selected === label.sourceEntityId || selected === label.id;
        const isFlagged = Boolean(label.diagnosticCode);
        const isExportedOrRoom = label.disposition === 'ExportTextNote' || label.disposition === 'RoomLabel';
        const fallbackLeft = `${(((label.position.x - bounds.minX) / spanX) * 80 + 10).toFixed(2)}%`;
        const fallbackTop = `${((1 - (label.position.y - bounds.minZ) / spanZ) * 80 + 10).toFixed(2)}%`;
        const translate = getTranslation(label.horizontalAlignment, label.verticalAlignment);
        const rotateDeg = Number.isFinite(label.rotationDeg) ? -label.rotationDeg : 0;

        return (
          <button
            key={label.id}
            ref={(node) => {
              if (node) itemRefs.current.set(label.id, node);
              else itemRefs.current.delete(label.id);
            }}
            type="button"
            tabIndex={-1}
            dir="auto"
            data-testid={`viewport-label-${label.id}`}
            data-disposition={label.disposition}
            data-rotation={label.rotationDeg}
            title={`${label.text} (${label.layer} · ${label.sourceKind})`}
            onClick={(event) => {
              event.stopPropagation();
              select(label.sourceEntityId);
            }}
            style={{
              left: fallbackLeft,
              top: fallbackTop,
              transform: `${translate} rotate(${rotateDeg.toFixed(2)}deg)`,
              transformOrigin: 'center center',
            }}
            className={cn(
              'pointer-events-auto absolute inline-flex max-w-[220px] items-center gap-1 rounded border px-1.5 py-0.5 text-[11px] leading-tight font-medium whitespace-pre shadow-2xs transition-colors',
              isSelected
                ? 'z-20 border-primary bg-primary text-primary-foreground'
                : isFlagged
                  ? 'border-status-amber-border bg-status-amber-bg/95 text-status-amber hover:bg-status-amber-bg'
                  : isExportedOrRoom
                    ? 'border-status-green-border bg-status-green-bg/95 text-status-green hover:bg-status-green-bg'
                    : 'border-border bg-card/90 text-foreground hover:bg-accent',
            )}
          >
            <span className="truncate">{label.text}</span>
          </button>
        );
      })}
    </div>
  );
}
