import { useTranslation } from 'react-i18next';
import { useFirmProfilesQuery } from '@/features/project-import/api/useFirmProfilesQuery';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import { Badge } from '@/shared/ui/badge';
import { Button } from '@/shared/ui/button';
import { Label } from '@/shared/ui/label';
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from '@/shared/ui/select';
import { Skeleton } from '@/shared/ui/skeleton';

export function FirmProfileSection() {
  const { t } = useTranslation();
  const { data: profiles = [], isLoading } = useFirmProfilesQuery();
  const templateOverride = useProjectImportStore((s) => s.templateOverride);
  const selectedProfileId = useProjectImportStore((s) => s.selectedProfileId);
  const jobStatus = useProjectImportStore((s) => s.jobStatus);
  const isStartingJob = useProjectImportStore((s) => s.isStartingJob);
  const selectProfile = useProjectImportStore((s) => s.selectProfile);
  const setRulesSheetOpen = useProjectImportStore((s) => s.setRulesSheetOpen);

  const selected = profiles.find((p) => p.id === selectedProfileId) ?? profiles[0];
  const isBusy = jobStatus === 'running' || jobStatus === 'validating' || isStartingJob;

  return (
    <section className="min-w-0 space-y-2" aria-label={t('projectImport.profileLabel')}>
      <div className="flex min-w-0 items-center justify-between gap-2">
        <Label htmlFor="firm-profile-select" className="min-w-0 truncate text-xs font-medium text-muted-foreground">
          {t('projectImport.profileLabel')}
        </Label>
        <Button
          type="button"
          variant="link"
          size="xs"
          className="h-auto shrink-0 p-0 font-mono"
          disabled={!selected}
          onClick={() => setRulesSheetOpen(true)}
        >
          {t('projectImport.editRules')}
        </Button>
      </div>

      {isLoading ? (
        <Skeleton className="h-9 w-full rounded-md" />
      ) : (
        <Select
          value={selected?.id ?? ''}
          onValueChange={selectProfile}
          disabled={isBusy || profiles.length === 0}
        >
          <SelectTrigger id="firm-profile-select" className="w-full bg-muted text-xs">
            <SelectValue placeholder={t('projectImport.selectProfilePlaceholder')} />
          </SelectTrigger>
          <SelectContent>
            {profiles.map((option) => (
              <SelectItem key={option.id} value={option.id} className="text-xs">
                {option.profile.name}
              </SelectItem>
            ))}
          </SelectContent>
        </Select>
      )}

      {selected && (
        <div className="flex min-w-0 flex-wrap items-center gap-1">
          <Badge variant="outline" className="whitespace-nowrap rounded-sm bg-muted px-1.5 py-0.5 font-mono text-[11px] font-normal">
            {t('projectImport.unitsLabel', { units: selected.units })}
          </Badge>
          <Badge variant="outline" className="whitespace-nowrap rounded-sm bg-muted px-1.5 py-0.5 font-mono text-[11px] font-normal">
            {templateOverride?.split(/[/\\]/).at(-1) ?? selected.templateName}
          </Badge>
          <Badge variant="secondary" className="whitespace-nowrap rounded-sm px-1.5 py-0.5 font-mono text-[11px] text-primary">
            {selected.revitTarget}
          </Badge>
        </div>
      )}
    </section>
  );
}
