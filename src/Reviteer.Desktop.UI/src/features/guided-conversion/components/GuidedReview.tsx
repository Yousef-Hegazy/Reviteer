import type { TFunction } from 'i18next';
import { useEffect, useRef, useState, type ReactNode } from 'react';
import { useAccountSession, useAccountSheetStore } from '@/features/account/api/useAccountSession';
import { type GuidedProvider, useGuidedQuestions, useGuidedSession } from '@/features/guided-conversion/api/useGuidedQuestions';
import { claimFreeOutput } from '@/features/guided-conversion/api/useFreeOutput';
import { AnsweredQuestionHistory } from '@/features/guided-conversion/components/AnsweredQuestionHistory';
import { GuidedReadyCard, GuidedSavedCard } from '@/features/guided-conversion/components/GuidedBuildCards';
import { GuidedComposer } from '@/features/guided-conversion/components/GuidedComposer';
import { GuidedProviderFields } from '@/features/guided-conversion/components/GuidedProviderFields';
import { GuidedBuildPlanSummary } from '@/features/guided-conversion/components/GuidedBuildPlanSummary';
import { GuidedFooterActions } from '@/features/guided-conversion/components/GuidedFooterActions';
import { GuidedQuoteSummary } from '@/features/guided-conversion/components/GuidedQuoteSummary';
import { GuidedStatusAlert } from '@/features/guided-conversion/components/GuidedStatusAlert';
import { QuestionCard } from '@/features/guided-conversion/components/QuestionCard';
import { budgetRefusalKey, currentReasonKey, recoveryKey } from '@/features/guided-conversion/hooks/guidedReasons';
import { getSendBlocker, useGuidedStage, type SendBlockerKind } from '@/features/guided-conversion/hooks/useGuidedStage';
import { providerConsentKey, useConversionMode } from '@/features/guided-conversion/store/useConversionMode';
import { usePartialExportConsentMutation } from '@/features/project-import/api/useBuildAuthority';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import type { GuidedIntentReason, GuidedIntentSnapshot, GuidedRecoveryAction } from '@/shared/contracts/generated';
import type { LocaleCode } from '@/shared/stores/useShellStore';
import { Button } from '@/shared/ui/button';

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
  /** Drawing intake, progress and other cards shown at the top of the transcript. */
  children?: ReactNode;
  /** Content of the composer settings popover (profile, template, chat language, output). */
  settings?: ReactNode;
  inputKey?: string | null;
  onAddDrawing?: () => void;
  onOpenRevit?: () => void;
}

export function GuidedReview({
  t, language, connected, ready, revision, canPrepare, preparing, hasDrawing, prepare,
  children, settings, onAddDrawing, onOpenRevit, inputKey,
}: GuidedReviewProps) {
  const intent = useGuidedSession((s) => s.intent);
  const selections = useGuidedSession((s) => s.selections);
  const select = useGuidedSession((s) => s.select);
  const trackedBuildJobId = useGuidedSession((s) => s.trackedBuildJobId);
  const completedBuildEvidence = useGuidedSession((s) => s.completedBuildEvidence);
  const note = useConversionMode((s) => s.draftNote);
  const setNote = useConversionMode((s) => s.setDraftNote);
  const consentedProviders = useConversionMode((s) => s.consentedProviders);
  const grantConsent = useConversionMode((s) => s.grantConsent);
  const account = useAccountSession();
  const openAccountFromSend = useAccountSheetStore((s) => s.openFromSend);
  const resumeSend = useAccountSheetStore((s) => s.resumeSend);
  const clearResumeSend = useAccountSheetStore((s) => s.clearResumeSend);
  const jobId = useProjectImportStore((s) => s.jobId);
  const importRevision = useProjectImportStore((s) => s.importRevision);
  const jobStatus = useProjectImportStore((s) => s.jobStatus);
  const [prepareError, setPrepareError] = useState<string | null>(null);
  const [provider, setProvider] = useState<GuidedProvider | null>(null);
  const { hostSnapshot, mutation, answer, runNeedsRefresh, refreshSnapshot } = useGuidedQuestions(intent);
  const headingRef = useRef<HTMLHeadingElement | null>(null);
  const actionsRef = useRef<HTMLDivElement | null>(null);
  const stageRef = useRef<HTMLParagraphElement | null>(null);
  const recoveryRef = useRef<HTMLDivElement | null>(null);
  const retryRef = useRef<HTMLButtonElement | null>(null);
  const reviewRef = useRef<HTMLButtonElement | null>(null);
  const savedRef = useRef<HTMLDivElement | null>(null);
  const lastSequence = useRef<number | null>(null);
  const answerSubmitting = useRef(false);
  const partialConsent = usePartialExportConsentMutation();
  // Simplified builds by itself once the review ends: the user already asked for a model by sending the drawing.
  const autoPartialKey = useRef<string | null>(null);

  const snapshot = hostSnapshot.data;
  const busy = mutation.isPending || answer.isPending || preparing;
  const flow = useGuidedStage({
    intent, snapshot, revision, answerPending: answer.isPending, busy, connected, ready, runNeedsRefresh,
    isFetching: hostSnapshot.isFetching, hasMutationError: mutation.isError || answer.isError,
    jobId, jobStatus, trackedBuildJobId, completedBuildEvidence,
  });
  const { stage, stale, records, answered, active, plan, needsRecovery, needsStatusRefresh, canRunReview,
    isBuilding, isModelSaved, savedRvtPath, checking } = flow;
  const managedPending = provider?.providerKind === 'ManagedDeepSeek' && account.isLoading && account.data === undefined;
  const managedSignedOut = provider?.providerKind === 'ManagedDeepSeek' && account.data?.signedIn === false;
  // After the review starts the composer sends an instruction turn: the note is re-asked with the existing answers (REG-08).
  const canInstruct = Boolean(intent && flow.loaded && flow.current && !stale && connected && !isBuilding && !isModelSaved &&
    snapshot?.state !== 'Completed' && note.trim().length > 0);
  const canSend = intent ? canInstruct : canPrepare && (connected ? Boolean(provider) && !managedPending : !ready);
  const blocker = getSendBlocker({
    hasDrawing, connected, ready, hasProvider: Boolean(provider), canPrepare, managedSignedOut: Boolean(managedSignedOut),
  });
  const consentNeeded = Boolean(provider && connected && !consentedProviders.includes(providerConsentKey(provider)));
  const budget = snapshot?.budget;

  useEffect(() => {
    if (resumeSend && connected && provider && !intent && account.data?.signedIn) {
      clearResumeSend();
      void allowReview();
    }
    // allowReview closes over the latest render; the guards above make this a one-shot per resume.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [resumeSend, connected, provider, intent, account.data?.signedIn, clearResumeSend]);

  const seenImportRevision = useRef(importRevision);
  const resetReview = mutation.mutate;
  useEffect(() => {
    if (seenImportRevision.current === importRevision) return;
    seenImportRevision.current = importRevision;
    if (!useGuidedSession.getState().intent) return;
    resetReview({ kind: 'reset' }, {
      onSettled: () => useGuidedSession.getState().setIntent(null),
    });
  }, [importRevision, resetReview]);

  useEffect(() => {
    if (!snapshot) return;
    const previousSequence = lastSequence.current;
    lastSequence.current = snapshot.sequence;
    if ((previousSequence === null || previousSequence === snapshot.sequence) && !needsStatusRefresh) return;
    const nearest = { block: 'nearest', behavior: 'auto' } as const;
    if (needsStatusRefresh) {
      retryRef.current?.focus({ preventScroll: true });
      retryRef.current?.scrollIntoView?.(nearest);
    } else if (stage === 'question') {
      headingRef.current?.focus({ preventScroll: true });
      actionsRef.current?.scrollIntoView?.(nearest);
    } else if (stage === 'ready') {
      reviewRef.current?.focus({ preventScroll: true });
      reviewRef.current?.scrollIntoView?.(nearest);
    } else if (needsRecovery) {
      recoveryRef.current?.focus({ preventScroll: true });
      retryRef.current?.scrollIntoView?.(nearest);
    } else if (checking || isBuilding || isModelSaved) {
      (stageRef.current ?? savedRef.current)?.focus({ preventScroll: true });
      (stageRef.current ?? savedRef.current)?.scrollIntoView?.(nearest);
    }
  }, [snapshot, stage, needsRecovery, needsStatusRefresh, checking, isBuilding, isModelSaved]);

  function instruct() {
    mutation.mutate({ kind: 'run', locale: language, note: note.trim(), instruction: true }, { onSuccess: () => setNote('') });
  }

  function send() {
    if (busy || !canSend) return;
    if (intent) {
      instruct();
      return;
    }
    if (!connected) {
      void localCheck();
      return;
    }
    void allowReview();
  }

  async function localCheck() {
    setPrepareError(null);
    const result = await prepare();
    if (!result.ok) setPrepareError(result.error ?? t('guided.prepareFailed'));
  }

  function submitAnswer(questionId: string, optionId: string) {
    if (answerSubmitting.current || answer.isPending) return;
    answerSubmitting.current = true;
    answer.mutate({ questionId, optionId }, { onSettled: () => { answerSubmitting.current = false; } });
  }

  function submitAnswerText(questionId: string, answerText: string) {
    if (answerSubmitting.current || answer.isPending) return;
    answerSubmitting.current = true;
    answer.mutate({ questionId, answerText }, { onSettled: () => { answerSubmitting.current = false; } });
  }

  /** Consent is remembered per provider and shown inline in the composer, so sending is a single step. */
  async function allowReview() {
    setPrepareError(null);
    if (!provider || !connected) return;
    if (provider.providerKind === 'ManagedDeepSeek' && !account.data?.signedIn) {
      openAccountFromSend();
      return;
    }
    grantConsent(providerConsentKey(provider));
    const prep = await prepare();
    if (!prep.ok) {
      setPrepareError(prep.error ?? t('guided.prepareFailed'));
      return;
    }
    const preparedIntent = { id: crypto.randomUUID(), revision: prep.revision, provider };
    try {
      const result = await mutation.mutateAsync({ kind: 'prepare', consent: true, intent: preparedIntent });
      if (!result?.current) {
        setPrepareError(prepareRejectedText(result));
        return;
      }
      const quoteAdmitted = provider.providerKind !== 'ManagedDeepSeek' ||
        (result.budget?.status === 'Admitted' && result.budget.estimatedMicroUsd != null &&
          result.budget.remainingJobs != null);
      if (quoteAdmitted) {
        await mutation.mutateAsync({ kind: 'run', locale: language, note: note.trim() || undefined });
        setNote('');
      }
    } catch {
      // Host state and mutation error render recovery details.
    }
  }

  function prepareRejectedText(result: GuidedIntentSnapshot | undefined) {
    if (!result) return t('guided.prepareRejected');
    return t(currentReasonKey(result));
  }

  function blockerAction(kind: SendBlockerKind) {
    if (kind === 'addDrawing') onAddDrawing?.();
    else if (kind === 'openRevit') onOpenRevit?.();
    else if (kind === 'signIn') openAccountFromSend();
  }

  function recoveryAction(action: GuidedRecoveryAction) {
    if (action === 'RecheckDrawing') recheck();
    else proposeRemaining();
  }

  async function approvePartial() {
    if (!intent || busy || partialConsent.isPending) return;
    try {
      // Simplified never sends the user to the Advanced drawer: claim a free output name (consent is refused when the
      // file exists), record consent, recheck so the review turns ready, and let the inline ready card build.
      const outputPath = useProjectImportStore.getState().outputPath;
      if (outputPath) await claimFreeOutput(outputPath).catch(() => undefined);
      await partialConsent.mutateAsync({ intentId: intent.id });
      mutation.mutate({ kind: 'recheck', locale: language });
    } catch {
      // The alert below explains the failure and offers retry.
    }
  }

  // The review ended with what can be built: record the scope and build it, once per drawing revision. The button stays
  // as a fallback when this attempt fails.
  const partialProposal = snapshot?.simplifiedRecovery?.partialExportProposal;
  useEffect(() => {
    if (!intent || snapshot?.state !== 'SimplifiedRecovery' || snapshot.simplifiedRecovery?.firstBlocker) return;
    if (!partialProposal?.hasPartialContent || partialProposal.buildableGeometryCount <= 0 || partialProposal.approved) return;
    if (!connected || !ready || busy || partialConsent.isPending) return;
    const key = `${intent.id}:${partialProposal.previewRevision}`;
    if (autoPartialKey.current === key) return;
    autoPartialKey.current = key;
    void approvePartial();
  });

  function runReview() {
    if (!intent || !canRunReview) return;
    mutation.mutate({ kind: 'run', locale: language, note: note.trim() || undefined }, { onSuccess: () => setNote('') });
  }

  function recheck() {
    if (!intent || !snapshot || busy) return;
    if (budget?.status === 'Refused') mutation.mutate({ kind: 'prepare', intent, consent: true });
    else mutation.mutate({ kind: 'recheck', locale: language });
  }

  function retry() {
    if (!intent || !snapshot || busy) return;
    if (budget?.status === 'Refused') {
      mutation.mutate({ kind: 'prepare', intent, consent: true });
      return;
    }
    mutation.mutate({ kind: 'run', locale: language, note: note.trim() || undefined }, { onSuccess: () => setNote('') });
  }

  async function checkStatus() {
    const result = await refreshSnapshot();
    if (result.isError || result.data?.state === 'Checking') return;
    mutation.reset();
    answer.reset();
  }

  /** The AI proposes mappings for what is left, so the user never has to leave the chat (GUIDE-04). */
  function proposeRemaining() {
    if (!intent || busy) return;
    const layer = snapshot?.simplifiedRecovery?.firstBlocker?.cadLayerName;
    const note = t('guided.proposeRemainingNote', { layer: layer ?? t('guided.recovery.unnamedLayer') });
    mutation.mutate({ kind: 'run', locale: language, note, instruction: true });
  }

  const showRecoveryCard = snapshot?.state === 'SimplifiedRecovery' && snapshot.simplifiedRecovery &&
    !stale && !prepareError && !mutation.isError && !answer.isError;
  const errorDetail = !stale ? snapshot?.errorDetail : null;
  const recoveryText = prepareError
    ? prepareError
    : answer.error?.message && answer.error.message !== 'None'
      ? t(recoveryKey(answer.error.message as GuidedIntentReason))
      : mutation.error?.message
        ? t(recoveryKey(mutation.error.message as GuidedIntentReason))
        : t(currentReasonKey(snapshot));
  const showAlert = stale || needsRecovery || prepareError || mutation.isError || answer.isError ||
    hostSnapshot.isError || partialConsent.isError;

  return (
    <section className="flex min-h-0 flex-1 flex-col">
      <div className="min-h-0 flex-1 overflow-y-auto">
        <div className="mx-auto w-full max-w-3xl space-y-4 px-4 py-6">
        {children}
        {managedSignedOut && (
          <div className="flex items-center justify-between gap-2 rounded-lg border border-border bg-card p-3 text-sm text-muted-foreground">
            <span>{t('account.signedOutBanner')}</span>
            <Button type="button" size="sm" variant="outline" onClick={() => openAccountFromSend()}>
              {t('account.signedOutBannerAction')}
            </Button>
          </div>
        )}
        {intent && flow.current && snapshot && (
          <>
            <GuidedQuoteSummary t={t} language={language} budget={budget} providerKind={intent.provider.providerKind} />

            {(answer.isPending || checking || isBuilding) && (
              <p ref={stageRef} tabIndex={-1} role="status" className="text-sm text-muted-foreground focus:outline-none focus-visible:ring-2 focus-visible:ring-ring">
                {isBuilding ? t('guided.buildingInRevit') : checking ? t('guided.checking') : t('guided.working')}
              </p>
            )}
            {isModelSaved && (
              <div ref={savedRef} tabIndex={-1} role="status" className="focus:outline-none">
                <GuidedSavedCard t={t} path={savedRvtPath} />
              </div>
            )}

            {snapshot.state === 'AwaitingAnswer' && active && (
              <div aria-live="polite" className="space-y-2">
                {snapshot.deliveryMode === 'AppManagedBatch' && records.length > 1 && (
                  <p className="text-sm text-muted-foreground" role="status">
                    {t('guided.questionProgress', { current: active.question.order, total: records.length })}
                  </p>
                )}
                <QuestionCard question={active.question} selected={selections[active.question.id]}
                  disabled={!connected || answer.isPending} focusHeading headingRef={headingRef} actionsRef={actionsRef}
                  t={t} onSelect={(option) => select(active.question.id, option)}
                  onSubmit={(optionId) => submitAnswer(active.question.id, optionId)}
                  onSubmitText={(text) => submitAnswerText(active.question.id, text)} />
              </div>
            )}

            <AnsweredQuestionHistory records={answered} t={t} onAnswer={submitAnswer} onAnswerText={submitAnswerText}
              disabled={!connected || answer.isPending} />

            {snapshot.state === 'ReadyForApproval' && plan && <GuidedBuildPlanSummary plan={plan} t={t} />}

            {stage === 'ready' && plan && (
              <GuidedReadyCard t={t} plan={plan} inputKey={inputKey} connected={connected} ready={ready} busy={busy}
                buttonRef={reviewRef} autoStart />
            )}

            {snapshot.state === 'Preparing' && intent.provider.providerKind === 'ManagedDeepSeek' && budget?.status === 'Refused' && (
              <div role="alert" className="rounded-md border border-status-amber-border bg-status-amber-bg p-3 text-sm text-status-amber">
                {t(budgetRefusalKey(budget.refusalCode))}
              </div>
            )}

            {canRunReview && (
              <Button type="button" disabled={busy} onClick={runReview}>{t('guided.runReview')}</Button>
            )}
          </>
        )}

        {intent && !flow.loaded && !hostSnapshot.isError && (
          <p role="status" className="text-sm text-muted-foreground">{t('guided.loadingSnapshot')}</p>
        )}

        {showAlert && (
          <GuidedStatusAlert
            t={t} snapshot={snapshot} stale={stale} showRecoveryCard={Boolean(showRecoveryCard)} recoveryText={recoveryText}
            errorDetail={errorDetail} needsStatusRefresh={needsStatusRefresh} busy={busy} connected={connected} ready={ready}
            isFetching={hostSnapshot.isFetching} recoveryRef={recoveryRef} retryRef={retryRef}
            onRecoveryAction={recoveryAction} canAskAgain={needsRecovery && !showRecoveryCard && !stale && !snapshot?.retryable}
            onApprovePartial={() => void approvePartial()}
            onCheckStatus={() => void checkStatus()} onRetry={retry}
          />
        )}

        <GuidedFooterActions
          t={t} started={Boolean(intent)} busy={busy} onReset={() => mutation.mutate({ kind: 'reset' })}
        />
        </div>
      </div>

      <GuidedComposer t={t} note={note} onNote={setNote} busy={busy} canSend={canSend} blocker={blocker}
        onBlockerAction={blockerAction} started={Boolean(intent)} consentNeeded={consentNeeded}
        localHelp={hasDrawing && !connected && !blocker} settings={settings} onSend={send}
        aiChip={<GuidedProviderFields t={t} pinned={intent?.provider} onSelection={setProvider}
          onSwitch={() => mutation.mutate({ kind: 'reset' })} />} />
    </section>
  );
}
