import { useTranslation } from 'react-i18next';
import { useViewportModelQuery } from '@/features/viewport-3d/api/useViewportModelQuery';
import { useViewportStore } from '@/features/viewport-3d/store/useViewportStore';
import { Badge } from '@/shared/ui/badge';
import { Checkbox } from '@/shared/ui/checkbox';

export function collectDrawingLayerNames(data: ReturnType<typeof useViewportModelQuery>['data']): string[] {
  if (!data) return [];
  const names = [
    ...(data.layers ?? []),
    ...(data.rawCadGraph?.layers?.map((l) => l.name) ?? []),
    ...(data.semanticModel?.walls?.map((w) => w.sourceLayer).filter((x): x is string => Boolean(x)) ?? []),
    ...(data.semanticModel?.columns?.map((c) => c.sourceLayer).filter((x): x is string => Boolean(x)) ?? []),
  ];
  return Array.from(new Set(names));
}

export function LayerControls() {
  const { t } = useTranslation();
  const { data } = useViewportModelQuery();
  const hidden = useViewportStore((s) => s.hiddenLayers);
  const toggle = useViewportStore((s) => s.toggleLayer);
  const grid = useViewportStore((s) => s.grid);
  const toggleGrid = useViewportStore((s) => s.toggleGrid);
  const xref = useViewportStore((s) => s.xref);
  const toggleXref = useViewportStore((s) => s.toggleXref);
  const labels = useViewportStore((s) => s.labels);
  const toggleLabels = useViewportStore((s) => s.toggleLabels);
  const names = collectDrawingLayerNames(data);
  const visibleCount = names.filter((n) => !hidden.includes(n)).length;

  return (
    <section className="space-y-3 p-3" aria-label={t('viewport.layers')}>
      <div className="flex items-center justify-between">
        <h2 className="text-sm font-semibold">{t('viewport.layers')}</h2>
        <Badge variant="secondary">{visibleCount} / {names.length}</Badge>
      </div>
      {names.length === 0 ? (
        <p className="p-2 text-sm text-muted-foreground text-start">{t('viewport.noLayers')}</p>
      ) : (
        names.map((name) => (
          <label
            key={name}
            onMouseEnter={() => useViewportStore.getState().focusLayer(name)}
            onMouseLeave={() => useViewportStore.getState().focusLayer(null)}
            onFocus={() => useViewportStore.getState().focusLayer(name)}
            onBlur={() => useViewportStore.getState().focusLayer(null)}
            className="flex items-center justify-between gap-3 rounded-md bg-muted p-2 text-sm"
          >
            <span className="font-mono">{name}</span>
            <Checkbox checked={!hidden.includes(name)} onCheckedChange={() => toggle(name)} aria-label={name} />
          </label>
        ))
      )}
      <label className="flex items-center justify-between gap-3 p-2 text-sm">
        {t('viewport.grid')}
        <Checkbox checked={grid} onCheckedChange={toggleGrid} />
      </label>
      <label className="flex items-center justify-between gap-3 p-2 text-sm">
        {t('viewport.xref')}
        <Checkbox checked={xref} onCheckedChange={toggleXref} />
      </label>
      <label className="flex items-center justify-between gap-3 p-2 text-sm">
        {t('viewport.labels')}
        <Checkbox checked={labels} onCheckedChange={toggleLabels} />
      </label>
    </section>
  );
}
