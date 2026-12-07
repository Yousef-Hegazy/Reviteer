import { useTranslation } from 'react-i18next';
import type { CadCoordinationDecision, CadFileCoordinationSummary } from '@/shared/contracts/generated';
import { ScrollArea } from '@/shared/ui/scroll-area';
import { Sheet, SheetContent, SheetDescription, SheetHeader, SheetTitle } from '@/shared/ui/sheet';

export function isUnitOk(summary: CadFileCoordinationSummary): boolean {
  return (
    summary.unitStatus !== 'UnitlessNeedsScale' &&
    summary.unitStatus !== 'ContradictoryUnits' &&
    summary.blockingReasons.length === 0
  );
}

/** Plain-language status for one file: units first, then alignment. Never shows engine text. */
export function useFileStatusText() {
  const { t } = useTranslation();
  return (summary: CadFileCoordinationSummary): string => {
    const units = t(`projectImport.coordination.unitStatus.${summary.unitStatus}`, {
      defaultValue: t('projectImport.coordination.unitStatus.Verified'),
    });
    const alignment = t(`projectImport.coordination.alignmentStatus.${summary.alignmentStatus}`, {
      defaultValue: t('projectImport.coordination.alignmentStatus.Resolved'),
    });
    return `${units} · ${alignment}`;
  };
}

/** Review details: the technical evidence behind the one-line summary, with method names localized. */
export function CoordinationEvidenceSheet({ decision, open, onOpenChange }: {
  decision: CadCoordinationDecision;
  open: boolean;
  onOpenChange: (open: boolean) => void;
}) {
  const { t } = useTranslation();
  const statusText = useFileStatusText();
  return (
    <Sheet open={open} onOpenChange={onOpenChange}>
      <SheetContent className="flex flex-col gap-3 p-6" data-testid="coordination-evidence-sheet">
        <SheetHeader className="p-0 text-start">
          <SheetTitle>{t('projectImport.coordination.detailsTitle')}</SheetTitle>
          <SheetDescription>{t('projectImport.coordination.detailsDescription')}</SheetDescription>
        </SheetHeader>
        <ScrollArea className="min-h-0 flex-1">
          <ul className="space-y-3 pe-3 text-sm">
            {decision.files.map((summary) => (
              <li key={summary.fileId} className="space-y-1 rounded-md border border-border bg-card p-2.5">
                <p className="font-medium text-foreground"><bdi dir="auto">{summary.fileName}</bdi></p>
                <p className="text-muted-foreground">{statusText(summary)}</p>
                <dl className="grid grid-cols-[auto_1fr] gap-x-3 gap-y-0.5 text-xs text-muted-foreground">
                  <dt>{t('projectImport.coordination.evidenceUnits')}</dt>
                  <dd className="break-words" dir="auto">{summary.unitEvidence}</dd>
                  <dt>{t('projectImport.coordination.evidenceAlignment')}</dt>
                  <dd className="break-words">
                    {t(`projectImport.coordination.alignmentMethods.${summary.alignmentMethod}`, {
                      defaultValue: summary.alignmentMethod,
                    })}
                  </dd>
                </dl>
              </li>
            ))}
          </ul>
        </ScrollArea>
      </SheetContent>
    </Sheet>
  );
}
