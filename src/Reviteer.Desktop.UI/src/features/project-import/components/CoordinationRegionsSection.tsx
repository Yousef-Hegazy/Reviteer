import { useTranslation } from 'react-i18next';
import { REGION_ROLES, parseOptionalNumber } from '@/features/project-import/components/cadCoordinationOptions';
import type { CadRegionOverride, CadRegionRole, CadRegionSummary } from '@/shared/contracts/generated';
import { Badge } from '@/shared/ui/badge';
import { Input } from '@/shared/ui/input';
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/shared/ui/select';
import { Separator } from '@/shared/ui/separator';

interface CoordinationRegionsSectionProps {
  regions: readonly CadRegionSummary[];
  overrides: readonly CadRegionOverride[] | null | undefined;
  onUpdate: (regionId: string, patch: Partial<CadRegionOverride>) => void;
}

export function CoordinationRegionsSection({ regions, overrides, onUpdate }: CoordinationRegionsSectionProps) {
  const { t } = useTranslation();
  return (
    <>
      <Separator />
      <div className="space-y-2" data-testid="coordination-regions-section">
        <h4 className="text-xs font-semibold text-foreground">
          {t('projectImport.coordination.regionsSection')}
        </h4>
        <ul className="space-y-2">
          {regions.map((region) => {
            const regionOv = overrides?.find((r) => r.regionId === region.regionId);
            const activeRegionRole = regionOv?.role ?? region.role;
            return (
              <li
                key={region.regionId}
                className="space-y-1.5 rounded-md border border-border bg-muted p-2 text-xs"
              >
                <div className="flex items-center justify-between gap-2">
                  <div className="flex min-w-0 items-center gap-1.5">
                    <span className="font-mono text-xs font-medium text-foreground">
                      {region.regionId}
                    </span>
                    {region.roleConfidence === 'Uncertain' && (
                      <Badge variant="outline" className="border-status-amber-border bg-status-amber-bg px-1 py-0 text-xs font-medium text-status-amber">
                        {t('projectImport.coordination.uncertainRoleBadge')}
                      </Badge>
                    )}
                  </div>
                  <span className="truncate text-xs text-muted-foreground">
                    {region.sampleText ?? `${region.elementCount} entities`}
                  </span>
                </div>
                {(region.roleUncertaintyReason || region.roleEvidence) && (
                  <p className="text-xs text-muted-foreground">
                    {region.roleUncertaintyReason ?? region.roleEvidence}
                  </p>
                )}
                <div className="grid grid-cols-3 gap-1.5">
                  <Select
                    value={activeRegionRole}
                    onValueChange={(value) =>
                      onUpdate(region.regionId, { role: value as CadRegionRole })
                    }
                  >
                    <SelectTrigger
                      aria-label={t('projectImport.coordination.regionRoleLabel', { id: region.regionId })}
                      className="h-7 text-xs"
                    >
                      <SelectValue />
                    </SelectTrigger>
                    <SelectContent>
                      {REGION_ROLES.map((role) => (
                        <SelectItem key={role} value={role}>
                          {t(`projectImport.coordination.regionRoles.${role}`)}
                        </SelectItem>
                      ))}
                    </SelectContent>
                  </Select>
                  <Input
                    value={regionOv?.levelName ?? region.assignedLevelName ?? ''}
                    onChange={(e) =>
                      onUpdate(region.regionId, {
                        levelName: e.target.value || null,
                      })
                    }
                    placeholder={t('projectImport.coordination.levelNameLabel')}
                    aria-label={t('projectImport.coordination.regionLevelLabel', { id: region.regionId })}
                    className="h-7 text-xs"
                  />
                  <Input
                    type="number"
                    step="any"
                    value={
                      regionOv?.elevationMm !== undefined && regionOv?.elevationMm !== null
                        ? String(regionOv.elevationMm)
                        : region.assignedElevationMm !== undefined && region.assignedElevationMm !== null
                          ? String(region.assignedElevationMm)
                          : ''
                    }
                    onChange={(e) =>
                      onUpdate(region.regionId, {
                        elevationMm: parseOptionalNumber(e.target.value),
                      })
                    }
                    placeholder={t('projectImport.coordination.elevationLabel')}
                    aria-label={t('projectImport.coordination.regionElevationLabel', { id: region.regionId })}
                    className="h-7 font-mono text-xs tabular-nums"
                  />
                </div>
              </li>
            );
          })}
        </ul>
      </div>
    </>
  );
}
