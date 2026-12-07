import type { TFunction } from 'i18next';
import { ArrowUp, Settings2 } from 'lucide-react';
import type { ReactNode } from 'react';
import type { SendBlockerKind } from '@/features/guided-conversion/hooks/useGuidedStage';
import { Button } from '@/shared/ui/button';
import { Label } from '@/shared/ui/label';
import { Popover, PopoverContent, PopoverTrigger } from '@/shared/ui/popover';
import { Textarea } from '@/shared/ui/textarea';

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
  /** Once a review exists the blockers are hidden; the note box then sends an instruction turn. */
  started: boolean;
  onSend: () => void;
}

/** Chat composer: one blocker line with its action, inline consent note, AI chip, settings gear, Send. */
export function GuidedComposer({
  t, note, onNote, busy, canSend, blocker, onBlockerAction, localHelp, consentNeeded, aiChip, settings, started, onSend,
}: GuidedComposerProps) {
  const actionKey = blocker ? BLOCKER_ACTION[blocker] : undefined;
  return (
    <form className="mx-auto w-full max-w-3xl space-y-2 px-4 pb-4" onSubmit={(event) => {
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
      <div className="rounded-2xl border border-border bg-card shadow-sm focus-within:ring-[3px] focus-within:ring-ring/50">
        <Label htmlFor="guided-note" className="sr-only">{t('guided.note')}</Label>
        <Textarea id="guided-note" dir="auto" rows={1} value={note} maxLength={600}
          className="max-h-52 min-h-[2.75rem] resize-none border-0 bg-transparent shadow-none focus-visible:ring-0 dark:bg-transparent"
          placeholder={t(started ? 'guided.instructPlaceholder' : 'guided.notePlaceholder')}
          onChange={(event) => onNote(event.target.value)} disabled={busy}
          onKeyDown={(event) => {
            if (event.key !== 'Enter' || event.shiftKey || event.nativeEvent.isComposing) return;
            event.preventDefault();
            if (!busy && canSend) onSend();
          }} />
        <div className="flex items-center gap-2 px-2 pb-2">
          <div className="min-w-0 flex-1 truncate">{aiChip}</div>
          <Popover>
            <PopoverTrigger asChild>
              <Button type="button" variant="ghost" size="icon" aria-label={t('guided.settings')}>
                <Settings2 aria-hidden="true" />
              </Button>
            </PopoverTrigger>
            <PopoverContent align="end" className="w-80 space-y-3">
              <h3 className="text-sm font-semibold">{t('guided.settings')}</h3>
              {settings}
              <p className="text-xs text-muted-foreground">{t('guided.switchAiRestarts')}</p>
            </PopoverContent>
          </Popover>
          <Button type="submit" size="icon" className="rounded-full" aria-label={t('guided.send')} disabled={busy || !canSend}>
            <ArrowUp aria-hidden="true" />
          </Button>
        </div>
      </div>
    </form>
  );
}
