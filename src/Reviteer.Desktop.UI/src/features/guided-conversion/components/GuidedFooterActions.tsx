import type { TFunction } from 'i18next';
import type { Ref } from 'react';
import { Button } from '@/shared/ui/button';

interface GuidedFooterActionsProps {
  t: TFunction;
  started: boolean;
  showHandoff: boolean;
  busy: boolean;
  handoffRef: Ref<HTMLButtonElement>;
  onReset: () => void;
  onHandoff: () => void;
}

export function GuidedFooterActions({ t, started, showHandoff, busy, handoffRef, onReset, onHandoff }: GuidedFooterActionsProps) {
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
      {showHandoff && (
        <Button ref={handoffRef} type="button" variant="link" size="sm" disabled={busy} onClick={onHandoff}>
          {t('guided.handoff')}
        </Button>
      )}
    </div>
  );
}
