import { memo, useCallback, useEffect, useMemo, useRef, type MutableRefObject } from 'react';
import { useThree, type ThreeEvent } from '@react-three/fiber';
import { OrbitControls, OrthographicCamera, PerspectiveCamera } from '@react-three/drei';
import * as THREE from 'three';
import { useShellStore } from '@/shared/stores/useShellStore';
import type { LabelCameraProjector } from '@/features/viewport-3d/components/ViewportLabelsOverlay';
import { useViewportStore, type Highlight } from '@/features/viewport-3d/store/useViewportStore';
import type { GeometryBatch, GeometryRange, GeometryResponse } from '@/features/viewport-3d/workers/geometryBuilder';
import type { ViewportPreview } from '@/features/viewport-3d/api/previewFixture';
import { buildMergedOverlay, findRangeId, hitOffset } from '@/features/viewport-3d/components/pickRanges';
import { ViewportHoverController } from '@/features/viewport-3d/components/ViewportHoverController';

const noRaycast = () => undefined;

interface ViewportTokens {
  selection: string; error: string; exception: string; cad: string; wall: string; gridMajor: string; gridMinor: string;
}

/** Computed styles are read once per theme, never per hover/render. */
function readViewportTokens(): ViewportTokens {
  const style = getComputedStyle(document.documentElement);
  const token = (name: string) => style.getPropertyValue(name).trim();
  return {
    selection: token('--viewport-selection'), error: token('--viewport-error'), exception: token('--viewport-exception'),
    cad: token('cad'), wall: token('wall'),
    gridMajor: token('--viewport-grid-major'), gridMinor: token('--viewport-grid-minor'),
  };
}

function HighlightOverlay({geometry, ranges, lines, color}: {geometry: THREE.BufferGeometry; ranges: GeometryRange[]; lines: boolean; color: string}) {
  const overlay = useMemo(() => buildMergedOverlay(geometry, ranges), [geometry, ranges]);
  useEffect(() => () => overlay.dispose(), [overlay]);
  return lines
    ? <lineSegments geometry={overlay} renderOrder={2} raycast={noRaycast}><lineBasicMaterial color={color} depthTest={false}/></lineSegments>
    : <mesh geometry={overlay} renderOrder={2} raycast={noRaycast}><meshBasicMaterial color={color} depthTest={false} side={THREE.DoubleSide}/></mesh>;
}

const Batch = memo(function Batch({
  batch,
  color,
  tokens,
  lines = false,
  opacity = 1,
  isAmbiguous = false,
  highlights,
}: {
  batch: GeometryBatch;
  color: string;
  tokens: ViewportTokens;
  lines?: boolean;
  opacity?: number;
  isAmbiguous?: boolean;
  highlights: Record<string, Highlight>;
}) {
  const ids = useMemo(() => new Set(batch.ranges.map(r => r.id)), [batch]);
  // Only the batch that owns the hovered/selected id re-renders on hover/selection changes.
  const selected = useViewportStore(s => (s.selected !== null && ids.has(s.selected) ? s.selected : null));
  const hovered = useViewportStore(s => (s.hovered !== null && ids.has(s.hovered) ? s.hovered : null));
  const select = useViewportStore(s => s.select);
  const geometry = useMemo(() => {
    const g = new THREE.BufferGeometry();
    g.setAttribute('position', new THREE.BufferAttribute(batch.positions, 3));
    g.setIndex(new THREE.BufferAttribute(batch.indices, 1));
    return g;
  }, [batch]);
  useEffect(() => () => geometry.dispose(), [geometry]);
  const pick = useMemo(() => ({ ranges: batch.ranges, lines }), [batch, lines]);
  const marked = useMemo(
    () => (selected === null && hovered === null ? [] : batch.ranges.filter(r => r.id === selected || r.id === hovered)),
    [batch, selected, hovered],
  );
  const { amber, red } = useMemo(() => {
    const out = { amber: [] as GeometryRange[], red: [] as GeometryRange[] };
    if (isAmbiguous) return out;
    for (const r of batch.ranges) {
      if (r.id === selected || r.id === hovered) continue;
      const h = highlights[r.id];
      if (h === 'amber') out.amber.push(r);
      else if (h === 'red') out.red.push(r);
    }
    return out;
  }, [batch, highlights, isAmbiguous, selected, hovered]);
  const handleClick = (e: ThreeEvent<MouseEvent>) => {
    e.stopPropagation();
    select(findRangeId(batch.ranges, hitOffset(e, lines)));
  };
  return <>
    {lines ? (
      <lineSegments geometry={geometry} renderOrder={isAmbiguous ? 1 : 0} userData={{ pick }} onClick={handleClick}>
        <lineBasicMaterial color={color} transparent={opacity < 1} opacity={opacity} depthTest={!isAmbiguous}/>
      </lineSegments>
    ) : (
      <mesh geometry={geometry} userData={{ pick }} onClick={handleClick}>
        <meshBasicMaterial color={color} transparent={opacity < 1} opacity={opacity} side={THREE.DoubleSide}/>
      </mesh>
    )}
    {amber.length > 0 && <HighlightOverlay geometry={geometry} ranges={amber} lines={lines} color={tokens.exception}/>}
    {red.length > 0 && <HighlightOverlay geometry={geometry} ranges={red} lines={lines} color={tokens.error}/>}
    {marked.length > 0 && <HighlightOverlay geometry={geometry} ranges={marked} lines={lines} color={tokens.selection}/>}
  </>;
});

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
  const tokens = useMemo(() => readViewportTokens(), [theme]); // eslint-disable-line react-hooks/exhaustive-deps
  const pickRoot = useRef<THREE.Group>(null);
  const applyZoom = useCallback((zoomPercent: number) => {
    if (camera instanceof THREE.OrthographicCamera) camera.zoom = Math.min(size.width, size.height) / (extent * 1.4) * zoomPercent / 100;
    if (camera instanceof THREE.PerspectiveCamera) camera.zoom = zoomPercent / 100;
    camera.updateProjectionMatrix();
  }, [camera, extent, size.width, size.height]);
  // Fit/focus/mode: re-frames the camera. Deliberately NOT keyed on zoom so zooming keeps pan/orbit.
  useEffect(() => {
    camera.position.set(cx + (mode === '3d' ? extent : 0), extent * (mode === '3d' ? 1 : 2), cz + (mode === '3d' ? extent : 0));
    camera.up.set(0, 0, mode === '2d' ? -1 : 0);
    if (mode === '3d') camera.up.set(0, 1, 0);
    camera.lookAt(cx, 0, cz);
    applyZoom(useViewportStore.getState().zoom);
    controls.current?.target.set(cx, 0, cz);
    controls.current?.update();
    labelProjectorRef?.current?.(camera, size.width, size.height);
    invalidate();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [camera, cx, cz, extent, fitVersion, focusVersion, invalidate, labelProjectorRef, mode]);
  // Zoom / resize: only the projection changes; position, target and orbit are untouched.
  useEffect(() => {
    applyZoom(zoom);
    labelProjectorRef?.current?.(camera, size.width, size.height);
    invalidate();
  }, [applyZoom, camera, invalidate, labelProjectorRef, size.width, size.height, zoom]);
  useEffect(() => { invalidate(); }, [hidden, grid, xref, theme, focusedLayer, ambiguousLayers, highlights, invalidate]);
  const isAmbiguous = (layer: string) => ambiguousLayers.some(a => a.toLowerCase() === layer.toLowerCase());
  const isHidden = (layer: string) => !isAmbiguous(layer) && hidden.some(h => h.toLowerCase() === layer.toLowerCase());
  const isFocused = (layer: string) => Boolean(focusedLayer && focusedLayer.toLowerCase() === layer.toLowerCase());
  const layerStyle = (layer: string, baseToken: 'cad' | 'wall') => {
    const focused = isFocused(layer);
    const ambiguous = isAmbiguous(layer);
    return {
      opacity: focusedLayer && !focused ? (ambiguous ? 0.55 : 0.18) : 1,
      color: focused ? tokens.selection : ambiguous ? tokens.exception : tokens[baseToken],
      isAmbiguous: ambiguous && !focused,
    };
  };
  return <>
    <ViewportHoverController pickRoot={pickRoot}/>
    {mode === '2d' ? <OrthographicCamera makeDefault near={0.1} far={extent * 10}/> : <PerspectiveCamera makeDefault near={1} far={extent * 10} fov={45}/>}
    <OrbitControls
      ref={controls}
      makeDefault
      enableRotate={mode === '3d'}
      onChange={() => labelProjectorRef?.current?.(camera, size.width, size.height)}
    />
    {grid && <gridHelper args={[extent * 2, 20, tokens.gridMajor, tokens.gridMinor]} position={[cx, -10, cz]}/>}
    <group ref={pickRoot}>
      <mesh rotation={[-Math.PI / 2, 0, 0]} position={[cx, -20, cz]}><planeGeometry args={[extent * 10, extent * 10]}/><meshBasicMaterial visible={false} side={THREE.DoubleSide}/></mesh>
    {Object.entries(data.cad).map(([layer, batch]) => {
      const baseLayer = layer.replace(/::xref$/, '');
      return !isHidden(baseLayer) && (!layer.endsWith('::xref') || xref) && (
        <Batch key={`cad:${layer}`} batch={batch} lines highlights={highlights} tokens={tokens} {...layerStyle(baseLayer, 'cad')}/>
      );
    })}
    {Object.entries(data.columns).map(([layer, batch]) => !isHidden(layer) && (
      <Batch key={`col:${layer}`} batch={batch} highlights={highlights} tokens={tokens} {...layerStyle(layer, 'wall')}/>
    ))}
    {Object.entries(data.walls).map(([layer, batch]) => !isHidden(layer) && (
      <Batch key={`wall:${layer}`} batch={batch} highlights={highlights} tokens={tokens} {...layerStyle(layer, 'wall')}/>
    ))}
    </group>
  </>;
}
