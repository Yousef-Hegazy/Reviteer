import { Plus } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { useStandardsStore } from '@/features/standards-profiles/store/useStandardsStore';
import type { StandardsProfileItem } from '@/features/standards-profiles/types';
import { Button } from '@/shared/ui/button';
import { cn } from '@/shared/ui/cn';

interface ProfileRailProps {
  profiles: readonly StandardsProfileItem[];
}

export function ProfileRail({ profiles }: ProfileRailProps) {
  const { t } = useTranslation();
  const selectedProfileId = useStandardsStore((s) => s.selectedProfileId);
  const setSelectedProfileId = useStandardsStore((s) => s.setSelectedProfileId);
  const openNewProfileDialog = useStandardsStore((s) => s.openNewProfileDialog);

  const firmProfiles = profiles.filter((p) => p.category === 'firm');
  const regionalPresets = profiles.filter((p) => p.category === 'preset');

  return (
    <aside
      aria-label={t('standards.rail.label')}
      className="flex w-[260px] shrink-0 flex-col justify-between border-e border-border bg-card p-6 text-start"
    >
      <div className="space-y-8">
        <div className="space-y-1">
          <div className="px-2 pb-1 text-xs font-medium tracking-wider text-muted-foreground uppercase">
            {t('standards.rail.firmProfiles')}
          </div>
          {firmProfiles.length === 0 && (
            <p className="px-2 py-1.5 text-xs text-muted-foreground">
              {t('standards.rail.noFirmProfiles')}
            </p>
          )}
          {firmProfiles.map((item) => {
            const isSelected = item.id === selectedProfileId;
            return (
              <button
                key={item.id}
                type="button"
                onClick={() => setSelectedProfileId(item.id)}
                aria-current={isSelected ? 'true' : undefined}
                className={cn(
                  'flex w-full items-center justify-between gap-2 rounded-sm px-2 py-2 text-start text-[13px] transition-colors',
                  isSelected
                    ? 'bg-muted font-medium text-foreground'
                    : 'text-muted-foreground hover:bg-muted/60 hover:text-foreground',
                )}
              >
                <span className="truncate">{item.profile.name}</span>
                <span className="shrink-0 font-mono text-[11px] tabular-nums text-muted-foreground">
                  {item.version}
                </span>
              </button>
            );
          })}
        </div>

        <div className="space-y-1">
          <div className="px-2 pb-1 text-xs font-medium tracking-wider text-muted-foreground uppercase">
            {t('standards.rail.regionalPresets')}
          </div>
          {regionalPresets.map((item) => {
            const isSelected = item.id === selectedProfileId;
            const displayName = item.isReadOnlyPreset
              ? t(`standards.presets.${item.id}`, { defaultValue: item.profile.name })
              : item.profile.name;
            return (
              <button
                key={item.id}
                type="button"
                onClick={() => setSelectedProfileId(item.id)}
                aria-current={isSelected ? 'true' : undefined}
                className={cn(
                  'flex w-full items-center justify-between gap-2 rounded-sm px-2 py-2 text-start text-[13px] leading-snug transition-colors',
                  isSelected
                    ? 'bg-muted font-medium text-foreground'
                    : 'text-muted-foreground hover:bg-muted/60 hover:text-foreground',
                )}
              >
                <span className="line-clamp-2">{displayName}</span>
              </button>
            );
          })}
        </div>
      </div>

      <div className="border-t border-border pt-4">
        <Button
          type="button"
          variant="outline"
          size="sm"
          className="w-full justify-center"
          onClick={openNewProfileDialog}
        >
          <Plus className="me-1.5 h-4 w-4" aria-hidden="true" />
          {t('standards.actions.newProfile')}
        </Button>
      </div>
    </aside>
  );
}
