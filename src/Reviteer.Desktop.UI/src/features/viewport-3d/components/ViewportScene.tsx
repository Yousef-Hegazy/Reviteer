import { useEffect, useMemo, useRef, type MutableRefObject } from 'react';
import { useThree, type ThreeEvent } from '@react-three/fiber';
import { OrbitControls, OrthographicCamera, PerspectiveCamera } from '@react-three/drei';
import * as THREE from 'three';
import { useShellStore } from '@/shared/stores/useShellStore';
import type { LabelCameraProjector } from '@/features/viewport-3d/components/ViewportLabelsOverlay';
import { useViewportStore, type Highlight } from '@/features/viewport-3d/store/useViewportStore';
import type { GeometryBatch, GeometryRange, GeometryResponse } from '@/features/viewport-3d/workers/geometryBuilder';
import type { ViewportPreview } from '@/features/viewport-3d/api/previewFixture';

function HighlightOverlay({geometry, range, lines, color}: {geometry: THREE.BufferGeometry; range: GeometryRange; lines: boolean; color: string}) {
  const overlay = useMemo(() => {
    const g = new THREE.BufferGeometry();
    g.setAttribute('position', geometry.getAttribute('position'));
    g.setIndex(geometry.getIndex());
    g.setDrawRange(range.start, range.count);
    return g;
  }, [geometry, range]);
  useEffect(() => () => overlay.dispose(), [overlay]);
  return lines ? <lineSegments geometry={overlay} renderOrder={2}><lineBasicMaterial color={color} depthTest={false}/></lineSegments> : <mesh geometry={overlay} renderOrder={2}><meshBasicMaterial color={color} depthTest={false} side={THREE.DoubleSide}/></mesh>;
}

function Batch({
  batch,
  color,
  lines = false,
  opacity = 1,
  isAmbiguous = false,
  highlights,
}: {
  batch: GeometryBatch;
  color: string;
  lines?: boolean;
  opacity?: number;
  isAmbiguous?: boolean;
  highlights: Record<string, Highlight>;
}) {
  const selected = useViewportStore(s => s.selected);
  const hovered = useViewportStore(s => s.hovered);
  const select = useViewportStore(s => s.select);
  const hover = useViewportStore(s => s.hover);
  const theme = useShellStore(s => s.theme);
  const geometry = useMemo(() => {
    const g = new THREE.BufferGeometry();
    g.setAttribute('position', new THREE.BufferAttribute(batch.positions, 3));
    g.setIndex(new THREE.BufferAttribute(batch.indices, 1));
    return g;
  }, [batch]);
  useEffect(() => () => geometry.dispose(), [geometry]);
  const token = (name: string) => getComputedStyle(document.documentElement).getPropertyValue(name).trim();
  void theme;
  const handle = (event: ThreeEvent<PointerEvent>, action: (id: string | null) => void) => {
    event.stopPropagation();
    useViewportStore.getState().setCoords(event.point.x, event.point.z, event.point.y);
    const offset = lines ? event.index ?? -1 : (event.faceIndex ?? -1) * 3;
    action(batch.ranges.find(r => offset >= r.start && offset < r.start + r.count)?.id ?? null);
  };
  const marked = batch.ranges.filter(r => r.id === selected || r.id === hovered);
  const flagged = isAmbiguous
    ? []
    : batch.ranges.filter(r => r.id !== selected && r.id !== hovered && (highlights[r.id] === 'amber' || highlights[r.id] === 'red'));
  const selectionColor = token('--viewport-selection');
  const handlers = {
    onClick: (e: ThreeEvent<MouseEvent>) => {
      e.stopPropagation();
      const offset = lines ? e.index ?? -1 : (e.faceIndex ?? -1) * 3;
      select(batch.ranges.find(r => offset >= r.start && offset < r.start + r.count)?.id ?? null);
    },
    onPointerMove: (e: ThreeEvent<PointerEvent>) => handle(e, hover),
    onPointerOut: () => hover(null),
  };
  return <>
    {lines ? (
      <lineSegments geometry={geometry} renderOrder={isAmbiguous ? 1 : 0} {...handlers}>
        <lineBasicMaterial color={color} transparent={opacity < 1} opacity={opacity} depthTest={!isAmbiguous}/>
      </lineSegments>
    ) : (
      <mesh geometry={geometry} {...handlers}>
        <meshBasicMaterial color={color} transparent={opacity < 1} opacity={opacity} side={THREE.DoubleSide}/>
      </mesh>
    )}
    {flagged.map(range => (
      <HighlightOverlay
        key={`flag:${range.id}`}
        geometry={geometry}
        range={range}
        lines={lines}
        color={token(highlights[range.id] === 'red' ? '--viewport-error' : '--viewport-exception')}
      />
    ))}
    {marked.map(range => <HighlightOverlay key={range.id} geometry={geometry} range={range} lines={lines} color={selectionColor}/>)}
  </>;
}

export function ViewportScene({
  data,
  labelProjectorRef,
}: {
  data: GeometryResponse;
  preview: ViewportPreview;
  labelProjectorRef?: MutableRefObject<LabelCameraProjector | null>;
}) {
  const mode = useShellStore(s => s.cameraMode);
  const theme = useShellStore(s => s.theme);
  const hidden = useViewportStore(s => s.hiddenLayers);
  const focusedLayer = useViewportStore(s => s.focusedLayer);
  const ambiguousLayers = useViewportStore(s => s.ambiguousLayers);
  const highlights = useViewportStore(s => s.highlights);
  const grid = useViewportStore(s => s.grid);
  const xref = useViewportStore(s => s.xref);
  const fitVersion = useViewportStore(s => s.fitVersion);
  const focusBounds = useViewportStore(s => s.focusBounds);
  const focusVersion = useViewportStore(s => s.focusVersion);
  const zoom = useViewportStore(s => s.zoom);
  const {camera, invalidate, size} = useThree();
  const controls = useRef<React.ComponentRef<typeof OrbitControls>>(null);
  const b = focusBounds ?? data.bounds;
  const cx = (b.minX + b.maxX) / 2, cz = (b.minZ + b.maxZ) / 2;
  const extent = Math.max(b.maxX - b.minX, b.maxZ - b.minZ, 1000);
  useEffect(() => {
    camera.position.set(cx + (mode === '3d' ? extent : 0), extent * (mode === '3d' ? 1 : 2), cz + (mode === '3d' ? extent : 0));
    camera.up.set(0, 0, mode === '2d' ? -1 : 0);
    if (mode === '3d') camera.up.set(0, 1, 0);
    camera.lookAt(cx, 0, cz);
    if (camera instanceof THREE.OrthographicCamera) camera.zoom = Math.min(size.width, size.height) / (extent * 1.4) * zoom / 100;
    if (camera instanceof THREE.PerspectiveCamera) camera.zoom = zoom / 100;
    camera.updateProjectionMatrix();
    controls.current?.target.set(cx, 0, cz);
    controls.current?.update();
    labelProjectorRef?.current?.(camera, size.width, size.height);
    invalidate();
  }, [camera, cx, cz, extent, fitVersion, focusVersion, invalidate, labelProjectorRef, mode, size.width, size.height, zoom]);
  useEffect(() => { invalidate(); }, [hidden, grid, xref, theme, focusedLayer, ambiguousLayers, highlights, invalidate]);
  const token = (name: string) => getComputedStyle(document.documentElement).getPropertyValue(name).trim();
  const isAmbiguous = (layer: string) => ambiguousLayers.some(a => a.toLowerCase() === layer.toLowerCase());
  const isHidden = (layer: string) => !isAmbiguous(layer) && hidden.some(h => h.toLowerCase() === layer.toLowerCase());
  const isFocused = (layer: string) => Boolean(focusedLayer && focusedLayer.toLowerCase() === layer.toLowerCase());
  const layerStyle = (layer: string, baseToken: string) => {
    const focused = isFocused(layer);
    const ambiguous = isAmbiguous(layer);
    return {
      opacity: focusedLayer && !focused ? (ambiguous ? 0.55 : 0.18) : 1,
      color: token(focused ? '--viewport-selection' : ambiguous ? '--viewport-exception' : baseToken),
      isAmbiguous: ambiguous && !focused,
    };
  };
  return <>
    <mesh rotation={[-Math.PI / 2, 0, 0]} position={[cx, -20, cz]} onPointerMove={e => { useViewportStore.getState().setCoords(e.point.x, e.point.z, e.point.y); }}><planeGeometry args={[extent * 10, extent * 10]}/><meshBasicMaterial visible={false} side={THREE.DoubleSide}/></mesh>
    {mode === '2d' ? <OrthographicCamera makeDefault near={0.1} far={extent * 10}/> : <PerspectiveCamera makeDefault near={1} far={extent * 10} fov={45}/>}
    <OrbitControls
      ref={controls}
      makeDefault
      enableRotate={mode === '3d'}
      onChange={() => labelProjectorRef?.current?.(camera, size.width, size.height)}
    />
    {grid && <gridHelper args={[extent * 2, 20, token('--viewport-grid-major'), token('--viewport-grid-minor')]} position={[cx, -10, cz]}/>}
    {Object.entries(data.cad).map(([layer, batch]) => {
      const baseLayer = layer.replace(/::xref$/, '');
      return !isHidden(baseLayer) && (!layer.endsWith('::xref') || xref) && (
        <Batch key={`cad:${layer}`} batch={batch} lines highlights={highlights} {...layerStyle(baseLayer, '--viewport-cad')}/>
      );
    })}
    {Object.entries(data.columns).map(([layer, batch]) => !isHidden(layer) && (
      <Batch key={`col:${layer}`} batch={batch} highlights={highlights} {...layerStyle(layer, '--viewport-wall')}/>
    ))}
    {Object.entries(data.walls).map(([layer, batch]) => !isHidden(layer) && (
      <Batch key={`wall:${layer}`} batch={batch} highlights={highlights} {...layerStyle(layer, '--viewport-wall')}/>
    ))}
  </>;
}
