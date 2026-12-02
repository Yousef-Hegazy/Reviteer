import { AlertTriangle, CheckCircle2, Layers } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import type {
  BuildCategorySummary,
  ExcludedSummary,
  PreflightRegionSummary,
  UnknownLayerSummary,
} from '@/features/preflight-exceptions/types';
import { Alert, AlertDescription } from '@/shared/ui/alert';
import { Badge } from '@/shared/ui/badge';

interface PreflightSummaryCardProps {
  buildSummary?: BuildCategorySummary;
  excludedSummary?: ExcludedSummary;
  unknownLayers?: readonly UnknownLayerSummary[];
  regions?: readonly PreflightRegionSummary[];
  selectedRegionId?: string | null;
  amberCount: number;
  canBuildModel: boolean;
}

export function PreflightSummaryCard({
  buildSummary,
  excludedSummary,
  unknownLayers = [],
  regions = [],
  selectedRegionId,
  amberCount,
  canBuildModel,
}: PreflightSummaryCardProps) {
  const { t } = useTranslation();

  const selectedRegionIndex = selectedRegionId
    ? regions.findIndex((r) => r.id === selectedRegionId)
    : -1;
  const selectedRegion = selectedRegionIndex >= 0 ? regions[selectedRegionIndex] : null;
  const multiRegionEntries = regions.map((region, index) => ({
    region,
    index: index + 1,
    activeCount: region.activeCount ?? region.elementCount,
  }));
  const includedEntries = multiRegionEntries.filter((entry) => entry.activeCount > 0);
  const excludedEntries = multiRegionEntries.filter((entry) => entry.activeCount === 0);
  const roleExcludedEntries = excludedEntries.filter(
    (entry) =>
      entry.region.exclusionKind === 'role' ||
      entry.region.role === 'SectionElevation' ||
      entry.region.role === 'Detail' ||
      entry.region.role === 'Reference',
  );
  const manualExcludedEntries = excludedEntries.filter((entry) => !roleExcludedEntries.includes(entry));
  const totalActiveElements = multiRegionEntries.reduce((sum, entry) => sum + entry.activeCount, 0);
  const totalRegionElements = multiRegionEntries.reduce((sum, entry) => sum + entry.region.elementCount, 0);

  const categoryRows = buildSummary
    ? [
        { key: 'Walls', count: buildSummary.walls },
        { key: 'Doors', count: buildSummary.doors },
        { key: 'Windows', count: buildSummary.windows },
        { key: 'Columns', count: buildSummary.columns },
        { key: 'Floors', count: buildSummary.floors },
        { key: 'Roofs', count: buildSummary.roofs ?? 0 },
        { key: 'Shafts', count: buildSummary.shafts ?? 0 },
        { key: 'Stairs', count: buildSummary.stairs ?? 0 },
        { key: 'Rooms', count: buildSummary.rooms },
        { key: 'TextNotes', count: buildSummary.textNotes ?? 0 },
      ].filter((row) => row.count > 0)
    : [];

  const hasExcluded =
    Boolean(excludedSummary && (excludedSummary.elementCount > 0 || excludedSummary.regionCount > 0));
  const hasMissing = Boolean(buildSummary && buildSummary.missingCategories.length > 0);
  const showPartialNotice =
    canBuildModel && (amberCount > 0 || hasMissing || hasExcluded) && Boolean(buildSummary);

  if (!selectedRegion && !buildSummary && !hasExcluded && unknownLayers.length === 0) {
    return null;
  }

  return (
    <div className="min-w-0 space-y-2 rounded-md border bg-card p-2.5 text-xs">
      {selectedRegion ? (
        <div className="flex flex-wrap items-center gap-1.5 text-foreground">
          <Layers className="size-3.5 shrink-0 text-primary" aria-hidden="true" />
          <span className="font-medium">
            {t('preflight.summary.selectedRegion', {
              index: selectedRegionIndex + 1,
              width: ((selectedRegion.boundsMm.maxX - selectedRegion.boundsMm.minX) / 1000).toFixed(1),
              height: ((selectedRegion.boundsMm.maxY - selectedRegion.boundsMm.minY) / 1000).toFixed(1),
              count: selectedRegion.activeCount ?? selectedRegion.elementCount,
            })}
          </span>
          {selectedRegion.sampleText && (
            <span className="truncate font-mono text-[11px] text-muted-foreground">
              {selectedRegion.sampleText}
            </span>
          )}
        </div>
      ) : (
        regions.length > 1 && (
          <div className="flex flex-wrap items-center gap-1.5 text-foreground">
            <Layers className="size-3.5 shrink-0 text-primary" aria-hidden="true" />
            <span className="font-medium tabular-nums">
              {t('preflight.summary.multiRegionScope', {
                included: includedEntries.map((e) => e.index).join(', ') || '—',
                active: totalActiveElements,
                total: totalRegionElements,
              })}
            </span>
            {manualExcludedEntries.length > 0 && (
              <span className="text-muted-foreground tabular-nums">
                {t('preflight.summary.excludedRegionsList', {
                  excluded: manualExcludedEntries.map((e) => e.index).join(', '),
                })}
              </span>
            )}
            {roleExcludedEntries.length > 0 && (
              <span className="text-muted-foreground tabular-nums">
                {t('preflight.summary.roleExcludedRegionsList', {
                  excluded: roleExcludedEntries.map((e) => e.index).join(', '),
                })}
              </span>
            )}
          </div>
        )
      )}

      {buildSummary && (
        <div className="space-y-1">
          <div className="flex flex-wrap items-center gap-1.5">
            <CheckCircle2 className="size-3.5 shrink-0 text-status-green" aria-hidden="true" />
            <span className="font-medium text-foreground">{t('preflight.summary.willBuild')}:</span>
            {buildSummary.levels > 0 && (
              <Badge variant="secondary" className="font-mono text-[11px] tabular-nums">
                {buildSummary.levels} {t('preflight.summary.categories.Levels')}
              </Badge>
            )}
            {categoryRows.map((row) => (
              <Badge
                key={row.key}
                variant="outline"
                className="border-status-green-border bg-status-green-bg font-mono text-[11px] text-status-green tabular-nums"
              >
                {row.count} {t(`preflight.summary.categories.${row.key}`)}
              </Badge>
            ))}
          </div>
          {buildSummary.missingCategories.length > 0 && (
            <p className="text-[11px] text-muted-foreground">
              {t('preflight.summary.missingCategories', {
                categories: buildSummary.missingCategories
                  .map((cat) => t(`preflight.summary.categories.${cat}`))
                  .join(', '),
              })}
            </p>
          )}
        </div>
      )}

      {hasExcluded && excludedSummary && (
        <div className="flex flex-wrap items-center gap-1.5 text-[11px] text-muted-foreground">
          <Badge variant="secondary" className="tabular-nums">
            {t('preflight.summary.excludedCount', { count: excludedSummary.elementCount })}
          </Badge>
          {excludedSummary.layers.length > 0 && (
            <span className="truncate font-mono">
              {t('preflight.summary.excludedLayers', {
                layers: excludedSummary.layers.join(', '),
              })}
            </span>
          )}
        </div>
      )}

      {unknownLayers.length > 0 && (
        <div className="space-y-1">
          <p className="font-medium text-status-amber">{t('preflight.summary.unknownsHeading')}</p>
          <div className="flex flex-wrap gap-1">
            {unknownLayers.map((layer) => (
              <Badge
                key={layer.cadLayer}
                variant="outline"
                className="border-status-amber-border bg-status-amber-bg font-mono text-[11px] text-status-amber tabular-nums"
              >
                {layer.cadLayer} · {layer.elementCount}
              </Badge>
            ))}
          </div>
        </div>
      )}

      {showPartialNotice && (
        <Alert className="border-status-amber-border bg-status-amber-bg px-2.5 py-1.5 text-status-amber">
          <AlertTriangle className="size-3.5 shrink-0" aria-hidden="true" />
          <AlertDescription className="text-[11px] text-status-amber">
            {t('preflight.summary.partialNotice', { unresolved: amberCount })}
          </AlertDescription>
        </Alert>
      )}
    </div>
  );
}
