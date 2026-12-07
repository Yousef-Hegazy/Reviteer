import type { TFunction } from 'i18next';
import { Button } from '@/shared/ui/button';

interface GuidedFooterActionsProps {
  t: TFunction;
  started: boolean;
  busy: boolean;
  onReset: () => void;
}

export function GuidedFooterActions({ t, started, busy, onReset }: GuidedFooterActionsProps) {
  return (
    <div className="flex flex-wrap items-center gap-2">
      {started && (
        <>
          <Button type="button" variant="outline" disabled={busy} aria-describedby="guided-restart-hint" onClick={onReset}>
            {t('guided.restart')}
          </Button>
          <p id="guided-restart-hint" className="min-w-0 flex-1 text-xs text-muted-foreground">{t('guided.restartHint')}</p>
        </>
      )}
    </div>
  );
}
