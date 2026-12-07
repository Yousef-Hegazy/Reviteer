import { Eye } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { useViewportStore } from '@/features/viewport-3d/store/useViewportStore';
import { useShellStore } from '@/shared/stores/useShellStore';
import { Button } from '@/shared/ui/button';
import {
  DropdownMenu,
  DropdownMenuCheckboxItem,
  DropdownMenuContent,
  DropdownMenuLabel,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
} from '@/shared/ui/dropdown-menu';

/**
 * Bottom viewport toolbar: projection, fit, zoom, and a single "View" menu. The View menu is the only
 * place that toggles grid / XREF / labels, so the Layers tab only lists drawing layers.
 */
export function ViewportToolbar() {
  const { t } = useTranslation();
  const mode = useShellStore((s) => s.cameraMode);
  const setMode = useShellStore((s) => s.setCameraMode);
  const grid = useViewportStore((s) => s.grid);
  const toggleGrid = useViewportStore((s) => s.toggleGrid);
  const xref = useViewportStore((s) => s.xref);
  const toggleXref = useViewportStore((s) => s.toggleXref);
  const labelsVisible = useViewportStore((s) => s.labels);
  const toggleLabels = useViewportStore((s) => s.toggleLabels);
  const zoom = useViewportStore((s) => s.zoom);
  const setZoom = useViewportStore((s) => s.setZoom);
  const fit = useViewportStore((s) => s.fit);

  return (
    <div
      role="group"
      aria-label={t('viewport.projection')}
      className="absolute bottom-4 start-1/2 z-10 flex max-w-[calc(100%-1rem)] -translate-x-1/2 flex-wrap items-center justify-center gap-1 rounded-lg border bg-card p-1 shadow-md rtl:translate-x-1/2"
    >
      <Button type="button" size="sm" variant={mode === '2d' ? 'default' : 'ghost'} aria-pressed={mode === '2d'} onClick={() => setMode('2d')}>{t('viewport.plan')}</Button>
      <Button type="button" size="sm" variant={mode === '3d' ? 'default' : 'ghost'} aria-pressed={mode === '3d'} onClick={() => setMode('3d')}>{t('viewport.bim')}</Button>
      <Button type="button" size="sm" variant="ghost" onClick={fit}>{t('viewport.fit')}</Button>
      <DropdownMenu>
        <DropdownMenuTrigger asChild>
          <Button type="button" size="sm" variant="ghost" className="gap-1.5">
            <Eye className="size-3.5" aria-hidden="true" />
            {t('viewport.viewMenu')}
          </Button>
        </DropdownMenuTrigger>
        <DropdownMenuContent align="center" side="top">
          <DropdownMenuLabel>{t('viewport.viewMenu')}</DropdownMenuLabel>
          <DropdownMenuSeparator />
          <DropdownMenuCheckboxItem checked={grid} onCheckedChange={toggleGrid}>{t('viewport.grid')}</DropdownMenuCheckboxItem>
          <DropdownMenuCheckboxItem checked={xref} onCheckedChange={toggleXref}>{t('viewport.xref')}</DropdownMenuCheckboxItem>
          <DropdownMenuCheckboxItem checked={labelsVisible} onCheckedChange={toggleLabels}>{t('viewport.labels')}</DropdownMenuCheckboxItem>
        </DropdownMenuContent>
      </DropdownMenu>
      <Button type="button" size="icon-sm" variant="ghost" aria-label={t('viewport.zoomOut')} onClick={() => setZoom(zoom - 25)}>−</Button>
      <span className="font-mono text-xs tabular-nums">{zoom}%</span>
      <Button type="button" size="icon-sm" variant="ghost" aria-label={t('viewport.zoomIn')} onClick={() => setZoom(zoom + 25)}>+</Button>
    </div>
  );
}
