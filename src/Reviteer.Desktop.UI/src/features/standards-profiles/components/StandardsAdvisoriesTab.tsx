import { useTranslation } from 'react-i18next';
import { toast } from 'sonner';
import { useSaveStandardsProfileMutation } from '@/features/standards-profiles/api/useStandardsQueries';
import type { StandardsProfileItem } from '@/features/standards-profiles/types';
import { Switch } from '@/shared/ui/switch';
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from '@/shared/ui/table';
import { TabsContent } from '@/shared/ui/tabs';

export function StandardsAdvisoriesTab({ item }: { item: StandardsProfileItem } ) {
  const { t } = useTranslation();
  const saveProfileMutation = useSaveStandardsProfileMutation();
  const advisories = item.profile.complianceAdvisories;

  const handleToggleNajdiParapet = async (checked: boolean) => {
    if (!item.profile.complianceAdvisories) return;
    try {
      await saveProfileMutation.mutateAsync({
        id: item.id,
        name: item.profile.name,
        complianceAdvisories: {
          ...item.profile.complianceAdvisories,
          requiresSteppedNajdiParapet: checked,
        },
      });
    } catch (error) {
      toast.error(
        error instanceof Error ? error.message : t('standards.toasts.saveFailed'),
      );
    }
  };

  return (
      <TabsContent value="advisories" className="mt-4">
        <div className="overflow-hidden rounded-sm border border-border bg-card">
          <Table>
            <TableHeader>
              <TableRow className="bg-muted/60 hover:bg-muted/60">
                <TableHead>{t('standards.advisories.colRule')}</TableHead>
                <TableHead className="text-end">{t('standards.advisories.colThreshold')}</TableHead>
              </TableRow>
            </TableHeader>
            <TableBody>
              <TableRow>
                <TableCell className="text-[13px]">
                  {t('standards.advisories.maxGroundHeight')}
                </TableCell>
                <TableCell className="text-end font-mono text-xs tabular-nums">
                  {advisories?.maxGroundFloorHeightMm ?? 4500} mm
                </TableCell>
              </TableRow>
              <TableRow>
                <TableCell className="text-[13px]">
                  {t('standards.advisories.minHabitableCeiling')}
                </TableCell>
                <TableCell className="text-end font-mono text-xs tabular-nums">
                  {advisories?.minHabitableCeilingHeightMm ?? 2700} mm
                </TableCell>
              </TableRow>
              <TableRow>
                <TableCell className="text-[13px]">{t('standards.advisories.maxWwr')}</TableCell>
                <TableCell className="text-end font-mono text-xs tabular-nums">
                  {advisories?.maxSouthWestWwrPercent ?? 25}%
                </TableCell>
              </TableRow>
              <TableRow>
                <TableCell className="text-[13px]">
                  {t('standards.advisories.steppedParapet')}
                </TableCell>
                <TableCell className="text-end">
                  <Switch
                    aria-label={t('standards.advisories.steppedParapet')}
                    checked={advisories?.requiresSteppedNajdiParapet ?? false}
                    disabled={item.isReadOnlyPreset}
                    onCheckedChange={(checked) => void handleToggleNajdiParapet(checked)}
                  />
                </TableCell>
              </TableRow>
            </TableBody>
          </Table>
        </div>
      </TabsContent>
  );
}
