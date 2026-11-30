import { Layers } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import type { PreflightRegionSummary } from '@/features/preflight-exceptions/types';
import { Alert, AlertDescription } from '@/shared/ui/alert';
import { Badge } from '@/shared/ui/badge';
import { Button } from '@/shared/ui/button';

interface RegionSelectorAlertProps {
  regions: readonly PreflightRegionSummary[];
  selectedRegionId?: string | null;
  disabled: boolean;
  onKeepOnly: (region: PreflightRegionSummary) => void;
  onExclude: (region: PreflightRegionSummary) => void;
  onRestore?: (region: PreflightRegionSummary) => void;
}

export function RegionSelectorAlert({
  regions,
  selectedRegionId,
  disabled,
  onKeepOnly,
  onExclude,
  onRestore,
}: RegionSelectorAlertProps) {
  const { t } = useTranslation();

  if (regions.length <= 1) {
    return null;
  }

  return (
    <Alert className="border-status-amber-border bg-status-amber-bg text-xs">
      <Layers className="size-4 shrink-0 text-status-amber" aria-hidden="true" />
      <AlertDescription className="min-w-0 gap-2 text-xs">
        <p className="font-medium text-foreground">
          {t('preflight.regions.heading', { count: regions.length })}
        </p>
        <p className="text-muted-foreground">{t('preflight.regions.description')}</p>
        <div className="flex flex-col gap-1.5 pt-1">
          {regions.map((region, index) => {
            const width = ((region.boundsMm.maxX - region.boundsMm.minX) / 1000).toFixed(1);
            const height = ((region.boundsMm.maxY - region.boundsMm.minY) / 1000).toFixed(1);
            const isExcluded = region.status === 'excluded';
            const isSelected = selectedRegionId === region.id;
            return (
              <div
                key={region.id}
                className="flex flex-wrap items-center justify-between gap-1.5 rounded border bg-card px-2 py-1.5"
              >
                <div className="min-w-0 flex-1">
                  <div className="flex flex-wrap items-center gap-1.5">
                    <span className="font-medium">
                      {t('preflight.regions.regionLabel', { index: index + 1 })}
                    </span>
                    <Badge variant="secondary" className="font-mono text-[10px] tabular-nums" dir="ltr">
                      {t('preflight.regions.sizeMeters', { width, height })}
                    </Badge>
                    <span className="text-muted-foreground tabular-nums">
                      {t('preflight.layerElements', { count: region.activeCount ?? region.elementCount })}
                    </span>
                    {isSelected && (
                      <Badge variant="outline" className="border-status-green-border bg-status-green-bg text-[10px] text-status-green">
                        {t('preflight.regions.selectedBadge')}
                      </Badge>
                    )}
                    {isExcluded && (
                      <Badge variant="outline" className="text-[10px] text-muted-foreground">
                        {t('preflight.regions.excludedBadge')}
                      </Badge>
                    )}
                  </div>
                  {region.sampleText && (
                    <p className="truncate font-mono text-[11px] text-muted-foreground">
                      {region.sampleText}
                    </p>
                  )}
                </div>
                <div className="flex shrink-0 items-center gap-1">
                  {isExcluded && onRestore ? (
                    <Button
                      type="button"
                      size="xs"
                      variant="outline"
                      disabled={disabled}
                      onClick={() => onRestore(region)}
                    >
                      {t('preflight.regions.restore')}
                    </Button>
                  ) : (
                    <>
                      <Button
                        type="button"
                        size="xs"
                        variant="outline"
                        disabled={disabled || isSelected}
                        onClick={() => onKeepOnly(region)}
                      >
                        {t('preflight.regions.keepOnly')}
                      </Button>
                      <Button
                        type="button"
                        size="xs"
                        variant="ghost"
                        disabled={disabled}
                        onClick={() => onExclude(region)}
                      >
                        {t('preflight.regions.exclude')}
                      </Button>
                    </>
                  )}
                </div>
              </div>
            );
          })}
        </div>
      </AlertDescription>
    </Alert>
  );
}
