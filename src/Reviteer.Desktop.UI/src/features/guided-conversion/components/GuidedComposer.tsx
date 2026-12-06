import type { TFunction } from 'i18next';
import { ArrowUp, Settings2 } from 'lucide-react';
import type { ReactNode } from 'react';
import type { SendBlockerKind } from '@/features/guided-conversion/hooks/useGuidedStage';
import { Button } from '@/shared/ui/button';
import { Input } from '@/shared/ui/input';
import { Label } from '@/shared/ui/label';
import { Popover, PopoverContent, PopoverTrigger } from '@/shared/ui/popover';

const BLOCKER_TEXT: Record<SendBlockerKind, string> = {
  addDrawing: 'guided.blocker.addDrawing',
  openRevit: 'guided.blocker.openRevit',
  signIn: 'guided.blocker.signIn',
  chooseAi: 'guided.chooseAi',
  selectProfile: 'guided.selectProfileOrOutput',
};

const BLOCKER_ACTION: Partial<Record<SendBlockerKind, string>> = {
  addDrawing: 'guided.action.addDrawing',
  openRevit: 'guided.action.openRevit',
  signIn: 'guided.action.signIn',
};

interface GuidedComposerProps {
  t: TFunction;
  note: string;
  onNote: (value: string) => void;
  busy: boolean;
  canSend: boolean;
  blocker: SendBlockerKind | null;
  /** Primary action for the blocker; when absent only the explanation is shown. */
  onBlockerAction?: (kind: SendBlockerKind) => void;
  localHelp: boolean;
  consentNeeded: boolean;
  aiChip: ReactNode;
  settings: ReactNode;
  /** Once a review exists the input and Send are hidden; chip and settings stay. */
  started: boolean;
  onSend: () => void;
}

/** Chat composer: one blocker line with its action, inline consent note, AI chip, settings gear, Send. */
export function GuidedComposer({
  t, note, onNote, busy, canSend, blocker, onBlockerAction, localHelp, consentNeeded, aiChip, settings, started, onSend,
}: GuidedComposerProps) {
  const actionKey = blocker ? BLOCKER_ACTION[blocker] : undefined;
  return (
    <form className="space-y-2 border-t border-border bg-card p-3" onSubmit={(event) => {
      event.preventDefault();
      onSend();
    }}>
      {!started && blocker && (
        <div role="status" data-testid="guided-send-blocker" className="flex flex-wrap items-center gap-2 text-xs text-muted-foreground">
          <span>{t(BLOCKER_TEXT[blocker])}</span>
          {actionKey && onBlockerAction && (
            <Button type="button" size="xs" variant="outline" onClick={() => onBlockerAction(blocker)}>
              {t(actionKey)}
            </Button>
          )}
        </div>
      )}
      {!started && !blocker && localHelp && <p className="text-xs text-muted-foreground">{t('guided.localSendHelp')}</p>}
      {!started && !blocker && consentNeeded && (
        <p data-testid="guided-consent-note" className="text-xs text-muted-foreground">{t('guided.consentNote')}</p>
      )}
      <div className="flex items-center gap-2">
        {!started && <>
          <Label htmlFor="guided-note" className="sr-only">{t('guided.note')}</Label>
          <Input id="guided-note" dir="auto" value={note} maxLength={600} placeholder={t('guided.notePlaceholder')}
            onChange={(event) => onNote(event.target.value)} disabled={busy} />
        </>}
        <Popover>
          <PopoverTrigger asChild>
            <Button type="button" variant="outline" size="icon" aria-label={t('guided.settings')}>
              <Settings2 aria-hidden="true" />
            </Button>
          </PopoverTrigger>
          <PopoverContent align="end" className="w-80 space-y-3">
            <h3 className="text-sm font-semibold">{t('guided.settings')}</h3>
            {settings}
            <p className="text-xs text-muted-foreground">{t('guided.switchAiRestarts')}</p>
          </PopoverContent>
        </Popover>
        {!started && (
          <Button type="submit" size="icon" aria-label={t('guided.send')} disabled={busy || !canSend}>
            <ArrowUp aria-hidden="true" />
          </Button>
        )}
      </div>
      <div className="flex min-w-0 items-center">{aiChip}</div>
    </form>
  );
}
