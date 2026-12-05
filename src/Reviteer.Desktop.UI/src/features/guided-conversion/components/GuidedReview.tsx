import type { TFunction } from 'i18next';
import { useEffect, useState } from 'react';
import { useAccountSession, useAccountSheetStore } from '@/features/account/api/useAccountSession';
import { type GuidedProvider, useGuidedQuestions, useGuidedSession } from '@/features/guided-conversion/api/useGuidedQuestions';
import { GuidedProviderFields } from '@/features/guided-conversion/components/GuidedProviderFields';
import { QuestionCard } from '@/features/guided-conversion/components/QuestionCard';
import { useConversionMode } from '@/features/guided-conversion/store/useConversionMode';
import { getLocaleDirection, type LocaleCode } from '@/shared/stores/useShellStore';
import { Alert, AlertDescription } from '@/shared/ui/alert';
import { Button } from '@/shared/ui/button';
import {
  Dialog, DialogClose, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle,
} from '@/shared/ui/dialog';
import { Input } from '@/shared/ui/input';
import { Label } from '@/shared/ui/label';

interface GuidedReviewProps {
  t: TFunction;
  language: LocaleCode;
  connected: boolean;
  ready: boolean;
  revision: number;
  canPrepare: boolean;
  preparing: boolean;
  hasDrawing: boolean;
  prepare: () => Promise<{ ok: true; revision: number } | { ok: false; error?: string }>;
  onReview: () => void;
}

export function GuidedReview({ t, language, connected, ready, revision, canPrepare, preparing, hasDrawing, prepare, onReview }: GuidedReviewProps) {
  const intent = useGuidedSession((s) => s.intent);
  const selections = useGuidedSession((s) => s.selections);
  const select = useGuidedSession((s) => s.select);
  const setMode = useConversionMode((s) => s.setMode);
  const account = useAccountSession();
  const openAccountFromSend = useAccountSheetStore((s) => s.openFromSend);
  const resumeSend = useAccountSheetStore((s) => s.resumeSend);
  const clearResumeSend = useAccountSheetStore((s) => s.clearResumeSend);
  const [note, setNote] = useState('');
  const [prepareError, setPrepareError] = useState<string | null>(null);
  const [permissionOpen, setPermissionOpen] = useState(false);
  const [provider, setProvider] = useState<GuidedProvider | null>(null);
  const { snapshot, mutation, answer } = useGuidedQuestions(intent);

  useEffect(() => {
    if (resumeSend && connected && provider && !intent && account.data?.signedIn) {
      clearResumeSend();
      setPermissionOpen(true);
    }
  }, [resumeSend, connected, provider, intent, account.data?.signedIn, clearResumeSend]);
  const current = intent?.revision === revision && snapshot.data?.current !== false;
  const answers = snapshot.data?.answers;
  const questions = current ? (snapshot.data?.questions ?? []).filter((item) =>
    item.dependencyIds.every((id) => Boolean(answers?.[id]))) : [];
  const active = questions.find((item) => !answers?.[item.id]);
  const stale = Boolean(intent && !current);
  const needsAdvanced = snapshot.data?.advanced || intent?.advanced || mutation.error?.message === 'advanced';
  const canRun = connected && ready && current && !active && !intent?.complete && !needsAdvanced;
  const busy = mutation.isPending || preparing;
  const authPending = provider?.providerKind === 'ManagedDeepSeek' && account.isLoading && account.data === undefined;
  const canSend = intent ? canRun : canPrepare && (connected ? Boolean(provider) && !authPending : !ready);

  function send() {
    if (busy || !canSend) return;
    if (intent) {
      mutation.mutate({ kind: 'run', locale: language, note: note.trim() || undefined },
        { onSuccess: () => setNote('') });
    } else if (connected) {
      if (provider?.providerKind === 'ManagedDeepSeek' && !account.data?.signedIn) {
        openAccountFromSend();
        return;
      }
      setPermissionOpen(true);
    } else {
      void prepare();
    }
  }

  async function allowReview() {
    setPermissionOpen(false);
    setPrepareError(null);
    if (!provider || !connected) return;
    if (provider.providerKind === 'ManagedDeepSeek' && !account.data?.signedIn) {
      openAccountFromSend();
      return;
    }
    const prep = await prepare();
    if (!prep.ok) {
      setPrepareError(prep.error ?? t('guided.prepareFailed'));
      return;
    }
    const preparedRevision = prep.revision;
    try {
      await mutation.mutateAsync({
        kind: 'prepare',
        consent: true,
        intent: { id: crypto.randomUUID(), revision: preparedRevision, provider },
      });
      await mutation.mutateAsync({
        kind: 'run',
        locale: language,
        note: note.trim() || undefined,
      });
      setNote('');
    } catch {
      // Mutation error state renders the alert.
    }
  }

  async function handoff() {
    if (intent) {
      try {
        await mutation.mutateAsync({ kind: 'handoff' });
      } catch {
        // The local workspace remains available if the gateway is unreachable.
      }
    }
    setMode('advanced');
  }

  return (
    <section className="space-y-3">
      <GuidedProviderFields t={t} locked={Boolean(intent) || busy} pinned={intent?.provider} onSelection={setProvider} />
      <Dialog open={permissionOpen} onOpenChange={setPermissionOpen}>
          <DialogContent lang={language} dir={getLocaleDirection(language)} className="sm:max-w-sm" showCloseButton={false}>
            <DialogHeader>
              <DialogTitle>{t('guided.permissionTitle')}</DialogTitle>
              <DialogDescription>{t('guided.permissionBody')}</DialogDescription>
            </DialogHeader>
            <DialogFooter>
              <DialogClose asChild>
                <Button type="button" variant="outline">{t('guided.permissionCancel')}</Button>
              </DialogClose>
              <Button type="button" disabled={!connected || !canPrepare || !provider || busy}
                onClick={() => void allowReview()}>{t('guided.permissionAllow')}</Button>
            </DialogFooter>
          </DialogContent>
      </Dialog>
      {intent && current && (
        <>
          {intent.budget?.estimatedMicroUsd != null && intent.budget.remainingJobs != null ? (
            <dl className="space-y-1 rounded-md border border-border p-3 text-sm">
              <div className="flex justify-between gap-2">
                <dt>{t('guided.estimate')}</dt>
                <dd><bdi>{new Intl.NumberFormat(language, {
                  style: 'currency', currency: 'USD', maximumFractionDigits: 6,
                }).format(intent.budget.estimatedMicroUsd / 1_000_000)}</bdi></dd>
              </div>
              <div className="flex justify-between gap-2">
                <dt>{t('guided.allowance')}</dt>
                <dd><bdi>{new Intl.NumberFormat(language).format(intent.budget.remainingJobs)}</bdi></dd>
              </div>
            </dl>
          ) : <p className="text-sm text-muted-foreground">{t('guided.personalQuota')}</p>}
          <div aria-live="polite" className="space-y-2">
            {busy && <p className="text-sm text-muted-foreground" role="status">{t('guided.working')}</p>}
            {intent.provider.providerKind === 'ManagedDeepSeek' && questions.length > 0 && (
              <p className="text-sm text-muted-foreground">{t('guided.batch')}</p>
            )}
            {questions.map((question) => (
              <QuestionCard key={question.id} question={question} selected={selections[question.id]}
                answer={answers?.[question.id]} disabled={!connected || answer.isPending || active?.id !== question.id}
                t={t} onSelect={(option) => select(question.id, option)}
                onSubmit={(optionId) => {
                  answer.mutate({ questionId: question.id, optionId });
                }} />
            ))}
          </div>
          {intent.complete && questions.length === 0 && (
            <p className="text-sm text-muted-foreground" role="status">
              {t('guided.reviewCompleteNoQuestions')}
            </p>
          )}
          {intent.complete && <Button type="button" disabled={!connected || !ready || busy} onClick={onReview}>
            {t('guided.review')}
          </Button>}
        </>
      )}
      {(!intent || (current && !active && !intent.complete && !needsAdvanced)) && (
        <form className="space-y-2" onSubmit={(event) => {
          event.preventDefault();
          send();
        }}>
          <Label htmlFor="guided-note">{t('guided.note')}</Label>
          <div className="flex items-center gap-2">
            <Input id="guided-note" dir="auto" value={note} maxLength={600}
              onChange={(event) => setNote(event.target.value)} disabled={busy} />
            <Button type="submit" disabled={busy || !canSend}>
              {t('guided.send')}
            </Button>
          </div>
          {!hasDrawing && <p className="text-xs text-muted-foreground">{t('guided.addDrawing')}</p>}
          {hasDrawing && !connected && <p className="text-xs text-muted-foreground">{t('guided.localSendHelp')}</p>}
          {hasDrawing && connected && !provider && <p className="text-xs text-muted-foreground">{t('guided.chooseAi')}</p>}
          {hasDrawing && connected && provider && !canPrepare && <p className="text-xs text-muted-foreground">{t('guided.selectProfileOrOutput')}</p>}
          {intent?.budget && connected && <p className="text-xs text-muted-foreground">{t('guided.sendEstimateHelp')}</p>}
        </form>
      )}
      {(stale || needsAdvanced || Boolean(prepareError) || mutation.isError || answer.isError) && (
        <Alert><AlertDescription>
          {prepareError
            ? prepareError
            : mutation.error?.message?.startsWith('inference:')
            ? mutation.error.message.slice('inference:'.length)
            : t(stale ? 'guided.stale' : needsAdvanced ? 'guided.needsAdvanced' :
              mutation.error?.message === 'budget:entitlement_required' ? 'guided.budgetEntitlement' :
              mutation.error?.message === 'budget:monthly_allowance_exhausted' ? 'guided.budgetExhausted' :
              mutation.error?.message === 'budget:session_required' ? 'guided.budgetSession' :
              mutation.error?.message === 'budget:managed_ai_unavailable' || mutation.error?.message === 'budget:gateway_unconfigured' ? 'guided.budgetUnavailable' :
              mutation.error?.message?.startsWith('budget') ? 'guided.budgetError' : 'guided.failed')}
        </AlertDescription></Alert>
      )}
      <div className="flex flex-wrap gap-2 border-t border-border pt-2">
        {intent && <Button type="button" variant="outline" disabled={busy} onClick={() => mutation.mutate({ kind: 'reset' })}>
          {t('guided.restart')}
        </Button>}
        <Button type="button" variant="ghost" disabled={busy} onClick={() => void handoff()}>{t('guided.handoff')}</Button>
      </div>
    </section>
  );
}
