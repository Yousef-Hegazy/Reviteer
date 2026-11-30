import { useEffect, useState } from 'react';
import { Canvas } from '@react-three/fiber';
import { useTranslation } from 'react-i18next';
import { AmberExceptionDrawer } from '@/features/preflight-exceptions/components/AmberExceptionDrawer';
import { PreflightStatusTrigger } from '@/features/preflight-exceptions/components/PreflightStatusTrigger';
import { previewFixture } from '@/features/viewport-3d/api/previewFixture';
import { useViewportModelQuery } from '@/features/viewport-3d/api/useViewportModelQuery';
import { ViewportScene } from '@/features/viewport-3d/components/ViewportScene';
import { useViewportStore } from '@/features/viewport-3d/store/useViewportStore';
import type { GeometryResponse } from '@/features/viewport-3d/workers/geometryBuilder';
import { useShellStore } from '@/shared/stores/useShellStore';
import { Button } from '@/shared/ui/button';

export function ViewportCanvas() {
  const {t} = useTranslation();
  const {data: preview} = useViewportModelQuery();
  const [geometry, setGeometry] = useState<GeometryResponse | null>(null);
  const mode = useShellStore(s => s.cameraMode);
  const setMode = useShellStore(s => s.setCameraMode);
  const grid = useViewportStore(s => s.grid), toggleGrid = useViewportStore(s => s.toggleGrid);
  const xref = useViewportStore(s => s.xref), toggleXref = useViewportStore(s => s.toggleXref);
  const zoom = useViewportStore(s => s.zoom), setZoom = useViewportStore(s => s.setZoom);
  const fit = useViewportStore(s => s.fit), selected = useViewportStore(s => s.selected);
  useEffect(() => {
    if (!preview) {
      setGeometry(null);
      return;
    }
    const worker = new Worker(new URL('../workers/geometryWorker.ts', import.meta.url), {type: 'module'});
    worker.onmessage = (event: MessageEvent<GeometryResponse>) => setGeometry(event.data);
    worker.postMessage({id: 'preview', entities: preview.rawCadGraph.entities, blocks: preview.rawCadGraph.blocks, walls: preview.semanticModel.walls, openings: preview.semanticModel.openings, levels: preview.semanticModel.levels, rooms: preview.semanticModel.rooms, columns: preview.semanticModel.columns, slabs: preview.semanticModel.floorSlabs});
    return () => worker.terminate();
  }, [preview]);
  return <div className="relative h-full w-full flex-1 bg-viewport-bg">
    <div className="absolute inset-x-0 top-0 z-10 flex flex-wrap items-center justify-between gap-2 border-b bg-card px-4 py-2 text-xs">
      <span>{preview === previewFixture ? t('viewport.level') : (preview?.semanticModel.levels[0]?.name ?? t('viewport.level'))} · 1:50 · {t('viewport.units')}</span>
      <Coordinates />
      <span className="font-mono tabular-nums">{selected ? `${t('viewport.selection')}: ${selected}` : preview === previewFixture ? t('viewport.sample') : ''}</span>
      <PreflightStatusTrigger />
    </div>
    <Canvas frameloop="demand" dpr={[1, 2]} onPointerMissed={() => useViewportStore.getState().select(null)}>
      {geometry && preview && <ViewportScene data={geometry} preview={preview}/>}
    </Canvas>
    <AmberExceptionDrawer />
    <div role="group" aria-label={t('viewport.projection')} className="absolute bottom-4 start-1/2 flex -translate-x-1/2 flex-wrap items-center gap-1 rounded-lg border bg-card p-1 shadow-md rtl:translate-x-1/2">
      <Button type="button" size="sm" variant={mode === '2d' ? 'default' : 'ghost'} aria-pressed={mode === '2d'} onClick={() => setMode('2d')}>{t('viewport.plan')}</Button>
      <Button type="button" size="sm" variant={mode === '3d' ? 'default' : 'ghost'} aria-pressed={mode === '3d'} onClick={() => setMode('3d')}>{t('viewport.bim')}</Button>
      <Button type="button" size="sm" variant="ghost" onClick={fit}>{t('viewport.fit')}</Button>
      <Button type="button" size="sm" variant={grid ? 'secondary' : 'ghost'} aria-pressed={grid} onClick={toggleGrid}>{t('viewport.grid')}</Button>
      <Button type="button" size="sm" variant={xref ? 'secondary' : 'ghost'} aria-pressed={xref} onClick={toggleXref}>{t('viewport.xref')}</Button>
      <Button type="button" size="icon-sm" variant="ghost" aria-label={t('viewport.zoomOut')} onClick={() => setZoom(zoom - 25)}>−</Button>
      <span className="font-mono text-xs tabular-nums">{zoom}%</span>
      <Button type="button" size="icon-sm" variant="ghost" aria-label={t('viewport.zoomIn')} onClick={() => setZoom(zoom + 25)}>+</Button>
    </div>
  </div>;
}

function Coordinates() {
  const {t} = useTranslation();
  const coords = useViewportStore(s => s.coords);
  return <span className="font-mono tabular-nums" dir="ltr">{t('viewport.coords')} X: {coords.x.toFixed(0)} Y: {coords.y.toFixed(0)} Z: {coords.z.toFixed(0)}</span>;
}
