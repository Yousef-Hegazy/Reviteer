import { AlertTriangle } from 'lucide-react';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { usePreflightStore } from '@/features/preflight-exceptions/store/usePreflightStore';
import {
  groupWarnings,
  type WarningGroup,
  type WarningItemLookup,
} from '@/features/project-import/warningGroups';
import { Button } from '@/shared/ui/button';
import { ScrollArea } from '@/shared/ui/scroll-area';
import { Sheet, SheetContent, SheetDescription, SheetHeader, SheetTitle } from '@/shared/ui/sheet';

const TOP_GROUPS = 3;

function useWarningText() {
  const { t } = useTranslation();
  return {
    groupLabel: (group: WarningGroup) =>
      t(`projectImport.warningCodes.${group.code}.group`, {
        count: group.warnings.length,
        defaultValue: t('projectImport.warningCodes.other.group', { count: group.warnings.length }),
      }),
    itemLabel: (code: string, message: string, subject: string | null | undefined) =>
      subject
        ? t(`projectImport.warningCodes.${code}.item`, { subject, defaultValue: message })
        : message,
  };
}

export function WarningSummary({ warnings, items }: {
  warnings: readonly string[];
  items: WarningItemLookup;
}) {
  const { t } = useTranslation();
  const [open, setOpen] = useState(false);
  const { groupLabel, itemLabel } = useWarningText();
  if (warnings.length === 0) return null;
  const groups = groupWarnings(warnings, items);
  const top = groups.slice(0, TOP_GROUPS);
  const hiddenCount = groups.slice(TOP_GROUPS).reduce((sum, g) => sum + g.warnings.length, 0);

  return (
    <section
      data-testid="warning-summary"
      className="space-y-1.5 rounded-md border border-status-amber-border bg-status-amber-bg p-2 text-xs text-status-amber"
      aria-label={t('guided.warningDetails')}
    >
      <p className="flex items-center gap-1.5 font-semibold">
        <AlertTriangle className="size-3.5 shrink-0" aria-hidden="true" />
        <span className="min-w-0 flex-1">{t('guided.warningCount', { count: warnings.length })}</span>
      </p>
      <ul className="space-y-0.5">
        {top.map((group) => (
          <li key={group.code} className="flex items-baseline justify-between gap-2">
            <span className="min-w-0 break-words">{groupLabel(group)}</span>
            <span className="font-mono tabular-nums">{group.warnings.length}</span>
          </li>
        ))}
        {hiddenCount > 0 && (
          <li className="text-muted-foreground">{t('projectImport.warningMoreCount', { count: hiddenCount })}</li>
        )}
      </ul>
      <Button
        type="button"
        variant="outline"
        size="xs"
        className="h-auto max-w-full whitespace-normal py-1 text-start"
        onClick={() => setOpen(true)}
      >
        {t('projectImport.warningViewAll', { count: warnings.length })}
      </Button>

      <Sheet open={open} onOpenChange={setOpen}>
        <SheetContent className="flex flex-col gap-3 p-6">
          <SheetHeader className="p-0 text-start">
            <SheetTitle>{t('projectImport.warningSheetTitle')}</SheetTitle>
            <SheetDescription>{t('guided.warningCount', { count: warnings.length })}</SheetDescription>
          </SheetHeader>
          <ScrollArea className="min-h-0 flex-1">
            <div className="space-y-3 pe-3 text-sm text-foreground">
              {groups.map((group) => (
                <section key={group.code} className="space-y-1.5 rounded-md border border-border bg-card p-2.5">
                  <h4 className="font-semibold">{groupLabel(group)}</h4>
                  <ul className="space-y-1">
                    {group.warnings.map((w) => (
                      <li key={w.message} className="whitespace-normal break-words text-muted-foreground">
                        <bdi dir="auto">{itemLabel(group.code, w.message, w.subject)}</bdi>
                      </li>
                    ))}
                  </ul>
                  {group.code === 'unmapped_layer' && (
                    <Button
                      type="button"
                      variant="outline"
                      size="xs"
                      className="h-auto max-w-full whitespace-normal py-1 text-start"
                      onClick={() => {
                        setOpen(false);
                        usePreflightStore.getState().setDrawerOpen(true);
                      }}
                    >
                      {t('preflight.reviewLayers', { count: group.warnings.length })}
                    </Button>
                  )}
                </section>
              ))}
            </div>
          </ScrollArea>
        </SheetContent>
      </Sheet>
    </section>
  );
}
