import { useTranslation } from 'react-i18next';
import { useFirmProfilesQuery } from '@/features/project-import/api/useFirmProfilesQuery';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import { Badge } from '@/shared/ui/badge';
import { ScrollArea } from '@/shared/ui/scroll-area';
import { Separator } from '@/shared/ui/separator';
import {
  Sheet,
  SheetContent,
  SheetDescription,
  SheetHeader,
  SheetTitle,
} from '@/shared/ui/sheet';

export function ProfileRulesSheet() {
  const { t } = useTranslation();
  const isOpen = useProjectImportStore((s) => s.isRulesSheetOpen);
  const setRulesSheetOpen = useProjectImportStore((s) => s.setRulesSheetOpen);
  const selectedProfileId = useProjectImportStore((s) => s.selectedProfileId);
  const { data: profiles = [] } = useFirmProfilesQuery();

  const selected = profiles.find((p) => p.id === selectedProfileId) ?? profiles[0];
  if (!selected) {
    return null;
  }

  const { defaults, layerMappings, fallbackFamily } = selected.profile;
  const mappingEntries = Object.entries(layerMappings).filter(
    (entry): entry is [string, readonly string[]] => Array.isArray(entry[1]) && entry[1].length > 0,
  );

  return (
    <Sheet open={isOpen} onOpenChange={setRulesSheetOpen}>
      <SheetContent side="right" className="sm:max-w-md">
        <SheetHeader>
          <SheetTitle>{selected.profile.name}</SheetTitle>
          <SheetDescription>{t('projectImport.rulesReadonlyHint')}</SheetDescription>
        </SheetHeader>

        <ScrollArea className="flex-1 px-4 pb-4">
          <div className="space-y-4">
            <div className="space-y-2">
              <h4 className="text-xs font-semibold uppercase tracking-wide text-muted-foreground">
                {t('projectImport.defaultsHeading')}
              </h4>
              <dl className="grid grid-cols-2 gap-2 rounded-md border border-border bg-muted p-3 text-xs">
                <div>
                  <dt className="text-muted-foreground">{t('projectImport.groundFloorHeight')}</dt>
                  <dd className="font-mono tabular-nums text-foreground">
                    {defaults.floorToFloorGroundMm} {selected.units}
                  </dd>
                </div>
                <div>
                  <dt className="text-muted-foreground">{t('projectImport.slabThickness')}</dt>
                  <dd className="font-mono tabular-nums text-foreground">
                    {defaults.slabThicknessMm} {selected.units}
                  </dd>
                </div>
                <div>
                  <dt className="text-muted-foreground">{t('projectImport.doorHead')}</dt>
                  <dd className="font-mono tabular-nums text-foreground">
                    {defaults.doorHeadHeightMm} {selected.units}
                  </dd>
                </div>
                <div>
                  <dt className="text-muted-foreground">{t('projectImport.windowSill')}</dt>
                  <dd className="font-mono tabular-nums text-foreground">
                    {defaults.windowSillHeightMm} {selected.units}
                  </dd>
                </div>
              </dl>
            </div>

            <Separator />

            <div className="space-y-2">
              <h4 className="text-xs font-semibold uppercase tracking-wide text-muted-foreground">
                {t('projectImport.layerMappingsHeading')}
              </h4>
              <div className="space-y-2">
                {mappingEntries.map(([category, layers]) => (
                  <div
                    key={category}
                    className="flex items-center justify-between gap-2 rounded-md border border-border bg-card px-2.5 py-1.5 text-xs"
                  >
                    <span className="font-medium text-foreground">{category}</span>
                    <div className="flex flex-wrap justify-end gap-1">
                      {layers.map((layer) => (
                        <Badge key={layer} variant="secondary" className="rounded-sm font-mono">
                          {layer}
                        </Badge>
                      ))}
                    </div>
                  </div>
                ))}
              </div>
            </div>

            <Separator />

            <div className="text-xs text-muted-foreground">
              <span>{t('projectImport.fallbackFamily')}: </span>
              <span className="font-mono text-foreground">{fallbackFamily}</span>
            </div>
          </div>
        </ScrollArea>
      </SheetContent>
    </Sheet>
  );
}
