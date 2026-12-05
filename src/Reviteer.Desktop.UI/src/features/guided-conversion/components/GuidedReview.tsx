import type { TFunction } from 'i18next';
import { useState } from 'react';
import { type GuidedProvider, useGuidedQuestions, useGuidedSession } from '@/features/guided-conversion/api/useGuidedQuestions';
import { GuidedProviderFields } from '@/features/guided-conversion/components/GuidedProviderFields';
import { QuestionCard } from '@/features/guided-conversion/components/QuestionCard';
import { useConversionMode } from '@/features/guided-conversion/store/useConversionMode';
import type { LocaleCode } from '@/shared/stores/useShellStore';
import { Alert, AlertDescription } from '@/shared/ui/alert';
import { Button } from '@/shared/ui/button';
import { Checkbox } from '@/shared/ui/checkbox';
import { Input } from '@/shared/ui/input';
import { Label } from '@/shared/ui/label';

interface GuidedReviewProps {
  t: TFunction;
  language: LocaleCode;
  connected: boolean;
  ready: boolean;
  revision: number;
  onReview: () => void;
}

export function GuidedReview({ t, language, connected, ready, revision, onReview }: GuidedReviewProps) {
  const intent = useGuidedSession((s) => s.intent);
  const selections = useGuidedSession((s) => s.selections);
  const select = useGuidedSession((s) => s.select);
  const setMode = useConversionMode((s) => s.setMode);
  const [consent, setConsent] = useState(false);
  const [note, setNote] = useState('');
  const [provider, setProvider] = useState<GuidedProvider | null>(null);
  const { snapshot, mutation, answer } = useGuidedQuestions(intent);
  const current = intent?.revision === revision && snapshot.data?.current !== false;
  const answers = snapshot.data?.answers;
  const questions = current ? (snapshot.data?.questions ?? []).filter((item) =>
    item.dependencyIds.every((id) => Boolean(answers?.[id]))) : [];
  const active = questions.find((item) => !answers?.[item.id]);
  const stale = Boolean(intent && !current);
  const needsAdvanced = snapshot.data?.advanced || intent?.advanced || mutation.error?.message === 'advanced';
  const canRun = connected && ready && current && !active && !intent?.complete && !needsAdvanced;
  const busy = mutation.isPending;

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
      {!intent && (
        <>
          <div className="flex items-start gap-2">
            <Checkbox id="guided-consent" checked={consent} onCheckedChange={(checked) => setConsent(checked === true)} />
            <Label htmlFor="guided-consent" className="leading-snug">{t('guided.consent')}</Label>
          </div>
          <Button type="button" disabled={!connected || !ready || !consent || !provider || busy} onClick={() => {
            if (provider) mutation.mutate({
              kind: 'prepare',
              consent,
              intent: { id: crypto.randomUUID(), revision, provider },
            });
          }}>{t('guided.checkEstimate')}</Button>
        </>
      )}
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
          {canRun && (
            <form className="space-y-2" onSubmit={(event) => {
              event.preventDefault();
              if (!busy) mutation.mutate({ kind: 'run', locale: language, note: note.trim() || undefined },
                { onSuccess: () => setNote('') });
            }}>
              <Label htmlFor="guided-note">{t('guided.note')}</Label>
              <Input id="guided-note" dir="auto" value={note} maxLength={600}
                onChange={(event) => setNote(event.target.value)} disabled={busy} />
              <Button type="submit" disabled={busy}>
                {t(questions.length ? 'guided.continueQuestions' : 'guided.startQuestions')}
              </Button>
            </form>
          )}
          {intent.complete && <Button type="button" disabled={!connected || !ready || busy} onClick={onReview}>
            {t('guided.review')}
          </Button>}
        </>
      )}
      {(stale || needsAdvanced || mutation.isError || answer.isError) && (
        <Alert><AlertDescription>
          {t(stale ? 'guided.stale' : needsAdvanced ? 'guided.needsAdvanced' :
            mutation.error?.message === 'budget' ? 'guided.budgetError' : 'guided.failed')}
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
