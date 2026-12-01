import { Focus, Layers } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import type { PreflightRegionSummary } from '@/features/preflight-exceptions/types';
import { Alert, AlertDescription } from '@/shared/ui/alert';
import { Badge } from '@/shared/ui/badge';
import { Button } from '@/shared/ui/button';

interface RegionSelectorAlertProps {
  regions: readonly PreflightRegionSummary[];
  selectedRegionId?: string | null;
  focusedRegionId?: string | null;
  disabled: boolean;
  onFocusRegion?: (region: PreflightRegionSummary) => void;
  onKeepOnly: (region: PreflightRegionSummary) => void;
  onExclude: (region: PreflightRegionSummary) => void;
  onRestore?: (region: PreflightRegionSummary) => void;
  onEditRole?: (region: PreflightRegionSummary) => void;
}

export function RegionSelectorAlert({
  regions,
  selectedRegionId,
  focusedRegionId,
  disabled,
  onFocusRegion,
  onKeepOnly,
  onExclude,
  onRestore,
  onEditRole,
}: RegionSelectorAlertProps) {
  const { t } = useTranslation();

  if (regions.length <= 1) {
    return null;
  }

  const includedRegions = regions.filter((r) => (r.activeCount ?? r.elementCount) > 0);
  const uncertainRegions = regions.filter((r) => r.roleConfidence === 'Uncertain');
  const totalActive = regions.reduce((sum, r) => sum + (r.activeCount ?? r.elementCount), 0);
  const totalElements = regions.reduce((sum, r) => sum + r.elementCount, 0);

  return (
    <Alert className="border-status-amber-border bg-status-amber-bg text-xs">
      <Layers className="size-4 shrink-0 text-status-amber" aria-hidden="true" />
      <AlertDescription className="min-w-0 gap-2 text-xs">
        <p className="font-medium text-foreground">
          {t('preflight.regions.heading', { count: regions.length })}
        </p>
        <p className="text-muted-foreground">{t('preflight.regions.description')}</p>
        {uncertainRegions.length > 0 && (
          <p
            data-testid="uncertain-regions-warning"
            className="rounded border border-status-amber-border bg-card px-2 py-1 text-[11px] font-medium text-status-amber"
          >
            {t('preflight.regions.uncertainRolesWarning', { count: uncertainRegions.length })}
          </p>
        )}
        <div
          data-testid="region-export-scope-summary"
          className="flex flex-wrap items-center gap-1.5 rounded border bg-card px-2 py-1 text-[11px] font-medium text-foreground tabular-nums"
        >
          <span>
            {t('preflight.regions.exportScopeSummary', {
              included: includedRegions.length,
              total: regions.length,
              active: totalActive,
              totalElements,
            })}
          </span>
        </div>
        <div className="flex flex-col gap-1.5 pt-1">
          {regions.map((region, index) => {
            const width = ((region.boundsMm.maxX - region.boundsMm.minX) / 1000).toFixed(1);
            const height = ((region.boundsMm.maxY - region.boundsMm.minY) / 1000).toFixed(1);
            const totalCount = region.elementCount;
            const activeCount = region.activeCount ?? totalCount;
            const isExcluded = region.status === 'excluded' || activeCount === 0;
            const isRoleExcluded =
              isExcluded &&
              (region.exclusionKind === 'role' ||
                region.role === 'SectionElevation' ||
                region.role === 'Detail' ||
                region.role === 'Reference');
            const isManualExcluded = isExcluded && !isRoleExcluded;
            const isUncertain = region.roleConfidence === 'Uncertain';
            const isPartial = !isExcluded && (region.status === 'partial' || activeCount < totalCount);
            const isSelected = selectedRegionId === region.id;
            const isFocused = focusedRegionId === region.id;
            const translatedRole = region.role
              ? t(`projectImport.coordination.regionRoles.${region.role}`, { defaultValue: region.role })
              : t('projectImport.coordination.regionRoles.Reference');
            const explanation =
              region.roleUncertaintyReason ??
              (isRoleExcluded ? t('preflight.regions.excludedByRoleHint') : null) ??
              region.roleEvidence;
            return (
              <div
                key={region.id}
                data-testid={`region-row-${region.id}`}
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
                      {t('preflight.regions.activeOfTotal', { active: activeCount, total: totalCount })}
                    </span>
                    {isRoleExcluded ? (
                      <Badge variant="outline" className="text-[10px] text-muted-foreground">
                        {t('preflight.regions.excludedByRoleBadge', { role: translatedRole })}
                      </Badge>
                    ) : isManualExcluded ? (
                      <Badge variant="outline" className="text-[10px] text-muted-foreground">
                        {region.exclusionKind === 'manual'
                          ? t('preflight.regions.excludedManualBadge')
                          : t('preflight.regions.excludedBadge')}
                      </Badge>
                    ) : isPartial ? (
                      <Badge variant="outline" className="border-status-amber-border bg-status-amber-bg text-[10px] text-status-amber">
                        {t('preflight.regions.partialBadge')}
                      </Badge>
                    ) : (
                      <Badge variant="outline" className="border-status-green-border bg-status-green-bg text-[10px] text-status-green">
                        {isSelected ? t('preflight.regions.selectedBadge') : t('preflight.regions.includedBadge')}
                      </Badge>
                    )}
                    {isUncertain && (
                      <Badge variant="outline" className="border-status-amber-border bg-status-amber-bg text-[10px] text-status-amber">
                        {t('preflight.regions.uncertainRoleBadge')}
                      </Badge>
                    )}
                    {isFocused && (
                      <Badge variant="secondary" className="text-[10px]">
                        {t('preflight.regions.focusedBadge')}
                      </Badge>
                    )}
                  </div>
                  {region.sampleText && (
                    <p className="truncate font-mono text-[11px] text-muted-foreground">
                      {region.sampleText}
                    </p>
                  )}
                  {(isUncertain || isRoleExcluded) && explanation && (
                    <p className="text-[11px] text-muted-foreground">
                      {explanation}
                    </p>
                  )}
                </div>
                <div className="flex shrink-0 flex-wrap items-center gap-1">
                  {onFocusRegion && (
                    <Button
                      type="button"
                      size="xs"
                      variant={isFocused ? 'secondary' : 'ghost'}
                      aria-pressed={isFocused}
                      onClick={() => onFocusRegion(region)}
                    >
                      <Focus className="size-3" aria-hidden="true" />
                      <span>{isFocused ? t('preflight.regions.unfocus') : t('preflight.regions.focus')}</span>
                    </Button>
                  )}
                  {isRoleExcluded ? (
                    onEditRole && (
                      <Button
                        type="button"
                        size="xs"
                        variant="outline"
                        disabled={disabled}
                        onClick={() => onEditRole(region)}
                      >
                        {t('preflight.regions.editRole')}
                      </Button>
                    )
                  ) : isManualExcluded && onRestore ? (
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
                      {isPartial && onRestore && (
                        <Button
                          type="button"
                          size="xs"
                          variant="outline"
                          disabled={disabled}
                          onClick={() => onRestore(region)}
                        >
                          {t('preflight.regions.restore')}
                        </Button>
                      )}
                      {isUncertain && onEditRole && (
                        <Button
                          type="button"
                          size="xs"
                          variant="outline"
                          disabled={disabled}
                          onClick={() => onEditRole(region)}
                        >
                          {t('preflight.regions.editRole')}
                        </Button>
                      )}
                      <Button
                        type="button"
                        size="xs"
                        variant="outline"
                        disabled={disabled || (isSelected && !isPartial)}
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
