import type { TFunction } from 'i18next';
import { useEffect, useRef, useState } from 'react';
import { useAccountSession, useAccountSheetStore } from '@/features/account/api/useAccountSession';
import { type GuidedProvider, useGuidedQuestions, useGuidedSession } from '@/features/guided-conversion/api/useGuidedQuestions';
import { AnsweredQuestionHistory } from '@/features/guided-conversion/components/AnsweredQuestionHistory';
import { GuidedRecoveryCard } from '@/features/guided-conversion/components/GuidedRecoveryCard';
import { GuidedBuildPlanSummary } from '@/features/guided-conversion/components/GuidedBuildPlanSummary';
import { GuidedProviderFields } from '@/features/guided-conversion/components/GuidedProviderFields';
import { QuestionCard } from '@/features/guided-conversion/components/QuestionCard';
import { useConversionMode } from '@/features/guided-conversion/store/useConversionMode';
import { usePartialExportConsentMutation } from '@/features/project-import/api/useBuildAuthority';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import type { GuidedIntentReason, GuidedIntentSnapshot, GuidedRecoveryAction } from '@/shared/contracts/generated';
import { getLocaleDirection, type LocaleCode } from '@/shared/stores/useShellStore';
import { Alert, AlertDescription } from '@/shared/ui/alert';
import { Button } from '@/shared/ui/button';
import {
  Dialog, DialogClose, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle,
} from '@/shared/ui/dialog';
import { Collapsible, CollapsibleContent, CollapsibleTrigger } from '@/shared/ui/collapsible';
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

function recoveryKey(reason: GuidedIntentReason | undefined) {
  switch (reason) {
    case 'ProviderFailure': return 'guided.providerFailure';
    case 'InvalidProviderResponse': return 'guided.invalidProviderResponse';
    case 'ToolFailure':
    case 'ToolBlocked':
    case 'ToolLoopDetected':
    case 'IncompleteResponse': return 'guided.reviewIncomplete';
    case 'NoBuildableOutput': return 'guided.noBuildableOutput';
    case 'BuildPlanUnavailable': return 'guided.buildPlanUnavailable';
    case 'MappingReviewRequired': return 'guided.mappingReviewRequired';
    case 'EvidenceRequired': return 'guided.answerNeedsReview';
    case 'PreviewChanged': return 'guided.stale';
    default: return 'guided.needsAdvanced';
  }
}

function budgetRefusalKey(code?: string | null) {
  switch (code) {
    case 'monthly_allowance_exhausted': return 'guided.budgetExhausted';
    case 'entitlement_required': return 'guided.budgetEntitlement';
    case 'session_required': return 'guided.budgetSession';
    case 'managed_ai_unavailable':
    case 'gateway_unconfigured': return 'guided.budgetUnavailable';
    case 'provider_disabled':
    case 'provider_key_missing':
    case 'rate_policy_unavailable': return 'guided.budgetGatewayNotReady';
    case 'invalid_chat_request':
    case 'invalid_budget_request': return 'guided.budgetRequestRejected';
    default: return 'guided.budgetError';
  }
}

function currentReasonKey(snapshot: GuidedIntentSnapshot | undefined) {
  if (!snapshot) return 'guided.failed';
  if (snapshot.budget?.status === 'Refused') return budgetRefusalKey(snapshot.budget.refusalCode);
  if (snapshot.errorCode === 'QuotaExhausted') return 'guided.budgetExhausted';
  if (snapshot.errorCode === 'AttemptLimitReached') return 'guided.attemptLimitReached';
  if (snapshot.errorCode === 'ManagedProxyUnconfigured') return 'guided.budgetGatewayNotReady';
  if (snapshot.errorCode === 'ManagedAuthRequired') return 'guided.budgetSession';
  if (snapshot.errorCode === 'RateLimited') return 'guided.rateLimited';
  if (snapshot.errorCode === 'NetworkError' || snapshot.errorCode === 'Timeout') return 'guided.budgetUnavailable';
  return recoveryKey(snapshot.reason);
}

export function GuidedReview({
  t, language, connected, ready, revision, canPrepare, preparing, hasDrawing, prepare, onReview,
}: GuidedReviewProps) {
  const intent = useGuidedSession((s) => s.intent);
  const selections = useGuidedSession((s) => s.selections);
  const select = useGuidedSession((s) => s.select);
  const trackedBuildJobId = useGuidedSession((s) => s.trackedBuildJobId);
  const completedBuildEvidence = useGuidedSession((s) => s.completedBuildEvidence);
  const setMode = useConversionMode((s) => s.setMode);
  const account = useAccountSession();
  const openAccountFromSend = useAccountSheetStore((s) => s.openFromSend);
  const resumeSend = useAccountSheetStore((s) => s.resumeSend);
  const clearResumeSend = useAccountSheetStore((s) => s.clearResumeSend);
  const jobId = useProjectImportStore((s) => s.jobId);
  const importRevision = useProjectImportStore((s) => s.importRevision);
  const jobStatus = useProjectImportStore((s) => s.jobStatus);
  const [note, setNote] = useState('');
  const [prepareError, setPrepareError] = useState<string | null>(null);
  const [permissionOpen, setPermissionOpen] = useState(false);
  const [provider, setProvider] = useState<GuidedProvider | null>(null);
  const { hostSnapshot, mutation, answer, runNeedsRefresh, refreshSnapshot } = useGuidedQuestions(intent);
  const headingRef = useRef<HTMLHeadingElement | null>(null);
  const submitRef = useRef<HTMLButtonElement | null>(null);
  const stageRef = useRef<HTMLParagraphElement | null>(null);
  const recoveryRef = useRef<HTMLDivElement | null>(null);
  const retryRef = useRef<HTMLButtonElement | null>(null);
  const handoffRef = useRef<HTMLButtonElement | null>(null);
  const reviewRef = useRef<HTMLButtonElement | null>(null);
  const lastSequence = useRef<number | null>(null);
  const answerSubmitting = useRef(false);
  const partialConsent = usePartialExportConsentMutation();

  useEffect(() => {
    if (resumeSend && connected && provider && !intent && account.data?.signedIn) {
      clearResumeSend();
      setPermissionOpen(true);
    }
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

  const snapshot = hostSnapshot.data;
  const loaded = Boolean(snapshot);
  const current = Boolean(intent && intent.revision === revision && snapshot?.current !== false &&
    (!snapshot || snapshot.previewRevision === revision));
  const stale = Boolean(intent && loaded && !current);
  const records = current ? (snapshot?.questions ?? []) : [];
  const answered = records.filter((record) => Boolean(record.chosenOptionId));
  const completedIds = new Set(records.filter((record) =>
    record.chosenOptionId && (record.status === 'Resolved' || record.status === 'Deferred'))
    .map((record) => record.decisionId));
  const eligible = records.filter((record) => record.status === 'Open' &&
    record.question.dependencyIds.every((id) => completedIds.has(id)));
  const active = snapshot?.state === 'AwaitingAnswer' && snapshot.nextAction === 'AnswerQuestion'
    ? eligible[0]
    : undefined;
  const plan = snapshot?.buildPlan;
  const canReview = Boolean(current && snapshot?.state === 'ReadyForApproval' &&
    snapshot.nextAction === 'ApproveBuild' && plan?.validated &&
    plan.previewRevision === revision && plan.buildableGeometryCount > 0 &&
    snapshot.unresolvedDecisions.length === 0);
  const invalidPlan = snapshot?.state === 'ReadyForApproval' && !canReview;
  const needsRecovery = snapshot?.state === 'AdvancedRequired' || snapshot?.state === 'Retryable' ||
    snapshot?.state === 'Failed' || snapshot?.state === 'Cancelled' ||
    snapshot?.state === 'SimplifiedRecovery' || invalidPlan;
  const busy = mutation.isPending || answer.isPending || preparing;
  const authPending = provider?.providerKind === 'ManagedDeepSeek' && account.isLoading && account.data === undefined;
  const canSend = canPrepare && (connected ? Boolean(provider) && !authPending : !ready);
  const budget = snapshot?.budget;
  const hasManagedQuote = intent?.provider.providerKind === 'ManagedDeepSeek' && budget?.status === 'Admitted' &&
    budget.estimatedMicroUsd != null && budget.remainingJobs != null;
  const needsStatusRefresh = runNeedsRefresh ||
    ((mutation.isError || answer.isError) && snapshot?.state === 'Checking');
  const canRunReview = Boolean(intent && current && connected && ready && !busy &&
    !runNeedsRefresh && !hostSnapshot.isFetching &&
    snapshot?.state === 'Preparing' && snapshot.nextAction === 'ContinueCheck' &&
    (intent.provider.providerKind !== 'ManagedDeepSeek' || hasManagedQuote));
  const isBuilding = Boolean(snapshot?.acceptedBuildJobId && snapshot.state === 'Building' &&
    jobId === snapshot.acceptedBuildJobId && jobStatus === 'running');
  const savedRvtPath = completedBuildEvidence?.outputRvtPath;
  const isModelSaved = Boolean(intent && snapshot?.state === 'Completed' && snapshot.acceptedBuildJobId &&
    trackedBuildJobId === snapshot.acceptedBuildJobId && completedBuildEvidence?.intentId === intent.id &&
    completedBuildEvidence.jobId === snapshot.acceptedBuildJobId && savedRvtPath);
  const checking = snapshot?.state === 'Checking' || (answer.isPending && !active);

  useEffect(() => {
    if (!snapshot) return;
    const previousSequence = lastSequence.current;
    lastSequence.current = snapshot.sequence;
    if ((previousSequence === null || previousSequence === snapshot.sequence) && !needsStatusRefresh) return;

    if (needsStatusRefresh) {
      retryRef.current?.focus({ preventScroll: true });
      retryRef.current?.scrollIntoView?.({ block: 'nearest', behavior: 'auto' });
    } else if (active) {
      headingRef.current?.focus({ preventScroll: true });
      submitRef.current?.scrollIntoView?.({ block: 'nearest', behavior: 'auto' });
    } else if (canReview) {
      reviewRef.current?.focus({ preventScroll: true });
      reviewRef.current?.scrollIntoView?.({ block: 'nearest', behavior: 'auto' });
    } else if (needsRecovery) {
      recoveryRef.current?.focus({ preventScroll: true });
      (snapshot.retryable ? retryRef.current : handoffRef.current)
        ?.scrollIntoView?.({ block: 'nearest', behavior: 'auto' });
    } else if (checking || isBuilding || isModelSaved) {
      stageRef.current?.focus({ preventScroll: true });
      stageRef.current?.scrollIntoView?.({ block: 'nearest', behavior: 'auto' });
    }
  }, [snapshot, active, canReview, needsRecovery, needsStatusRefresh, checking, isBuilding, isModelSaved]);

  async function send() {
    if (busy || !canSend) return;
    if (connected) {
      if (provider?.providerKind === 'ManagedDeepSeek' && !account.data?.signedIn) {
        openAccountFromSend();
        return;
      }
      setPermissionOpen(true);
      return;
    }
    setPrepareError(null);
    const result = await prepare();
    if (!result.ok) setPrepareError(result.error ?? t('guided.prepareFailed'));
  }

  function submitAnswer(questionId: string, optionId: string) {
    if (answerSubmitting.current || answer.isPending) return;
    answerSubmitting.current = true;
    answer.mutate({ questionId, optionId }, {
      onSettled: () => { answerSubmitting.current = false; },
    });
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
    const key = currentReasonKey(result);
    return key === 'guided.needsAdvanced' ? t('guided.prepareRejected') : t(key);
  }

  function recoveryAction(action: GuidedRecoveryAction) {
    if (action === 'RecheckDrawing') {
      recheck();
      return;
    }
    void handoff();
  }

  async function approvePartial() {
    if (!intent || busy || partialConsent.isPending) return;
    try {
      await partialConsent.mutateAsync({ intentId: intent.id });
      onReview();
    } catch {
      // The alert below explains the failure; Advanced stays available as a secondary link.
    }
  }

  function runReview() {
    if (!intent || !canRunReview) return;
    mutation.mutate({ kind: 'run', locale: language, note: note.trim() || undefined }, {
      onSuccess: () => setNote(''),
    });
  }

  function recheck() {
    if (!intent || !snapshot || busy) return;
    if (budget?.status === 'Refused') {
      mutation.mutate({ kind: 'prepare', intent, consent: true });
      return;
    }
    mutation.mutate({ kind: 'recheck', locale: language });
  }

  function retry() {
    if (!intent || !snapshot || busy) return;
    if (budget?.status === 'Refused') {
      mutation.mutate({ kind: 'prepare', intent, consent: true });
      return;
    }
    mutation.mutate({ kind: 'run', locale: language, note: note.trim() || undefined }, {
      onSuccess: () => setNote(''),
    });
  }

  async function checkStatus() {
    const result = await refreshSnapshot();
    if (result.isError || result.data?.state === 'Checking') return;
    mutation.reset();
    answer.reset();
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

  const showRecoveryCard = snapshot?.state === 'SimplifiedRecovery' && snapshot.simplifiedRecovery &&
    !stale && !prepareError && !mutation.isError && !answer.isError;
  const errorDetail = !stale ? snapshot?.errorDetail : null;
  const [detailsOpen, setDetailsOpen] = useState(false);

  const recoveryText = prepareError
    ? prepareError
    : answer.error?.message && answer.error.message !== 'None'
      ? t(recoveryKey(answer.error.message as GuidedIntentReason))
      : mutation.error?.message
        ? t(recoveryKey(mutation.error.message as GuidedIntentReason))
        : t(currentReasonKey(snapshot));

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

      {intent && current && snapshot && (
        <>
          {budget?.status === 'Admitted' && budget.estimatedMicroUsd != null && budget.remainingJobs != null ? (
            <dl aria-label={t('guided.managedQuote')} className="space-y-1 rounded-md border border-border bg-card p-3 text-sm">
              <div className="flex justify-between gap-2">
                <dt>{t('guided.estimate')}</dt>
                <dd><bdi>{new Intl.NumberFormat(language, {
                  style: 'currency', currency: 'USD', maximumFractionDigits: 6,
                }).format(budget.estimatedMicroUsd / 1_000_000)}</bdi></dd>
              </div>
              <div className="flex justify-between gap-2">
                <dt>{t('guided.allowance')}</dt>
                <dd><bdi>{new Intl.NumberFormat(language).format(budget.remainingJobs)}</bdi></dd>
              </div>
            </dl>
          ) : intent.provider.providerKind !== 'ManagedDeepSeek' ? (
            <p className="text-sm text-muted-foreground">{t('guided.personalQuota')}</p>
          ) : null}

          {(answer.isPending || checking || isBuilding || isModelSaved) && (
            <p ref={stageRef} tabIndex={-1} role="status" className="text-sm text-muted-foreground focus:outline-none focus-visible:ring-2 focus-visible:ring-ring">
              {isModelSaved
                ? t('guided.modelSaved', { path: savedRvtPath })
                : isBuilding
                  ? t('guided.buildingInRevit')
                  : checking
                    ? t('guided.checking')
                    : t('guided.working')}
            </p>
          )}

          {snapshot.state === 'AwaitingAnswer' && active && (
            <div aria-live="polite" className="space-y-2">
              {snapshot.deliveryMode === 'AppManagedBatch' && records.length > 1 && (
                <p className="text-sm text-muted-foreground" role="status">
                  {t('guided.questionProgress', { current: active.question.order, total: records.length })}
                </p>
              )}
              <QuestionCard question={active.question} selected={selections[active.question.id]}
                disabled={!connected || answer.isPending} focusHeading headingRef={headingRef} submitRef={submitRef}
                t={t} onSelect={(option) => select(active.question.id, option)}
                onSubmit={(optionId) => submitAnswer(active.question.id, optionId)} />
            </div>
          )}

          <AnsweredQuestionHistory records={answered} t={t} />

          {snapshot.state === 'ReadyForApproval' && plan && (
            <GuidedBuildPlanSummary plan={plan} t={t} />
          )}

          {snapshot.state === 'Preparing' && intent.provider.providerKind === 'ManagedDeepSeek' && budget?.status === 'Refused' && (
            <div role="alert" className="rounded-md border border-status-amber-border bg-status-amber-bg p-3 text-sm text-status-amber">
              {t(budgetRefusalKey(budget.refusalCode))}
            </div>
          )}

          {canRunReview && (
            <Button type="button" disabled={busy} onClick={runReview}>
              {t('guided.runReview')}
            </Button>
          )}

          {canReview && (
            <Button ref={reviewRef} type="button" disabled={!connected || !ready || busy || !canReview}
              onClick={onReview}>{t('guided.review')}</Button>
          )}
        </>
      )}

      {intent && !loaded && !hostSnapshot.isError && (
        <p role="status" className="text-sm text-muted-foreground">{t('guided.loadingSnapshot')}</p>
      )}

      {!intent && (
        <form className="space-y-2" onSubmit={(event) => {
          event.preventDefault();
          void send();
        }}>
          {!intent && <>
            <Label htmlFor="guided-note">{t('guided.note')}</Label>
            <div className="flex items-center gap-2">
              <Input id="guided-note" dir="auto" value={note} maxLength={600}
                onChange={(event) => setNote(event.target.value)} disabled={busy} />
              <Button type="submit" disabled={busy || !canSend}>{t('guided.send')}</Button>
            </div>
            {!hasDrawing && <p className="text-xs text-muted-foreground">{t('guided.addDrawing')}</p>}
            {hasDrawing && !connected && <p className="text-xs text-muted-foreground">{t('guided.localSendHelp')}</p>}
            {hasDrawing && connected && !provider && <p className="text-xs text-muted-foreground">{t('guided.chooseAi')}</p>}
            {hasDrawing && connected && provider && !canPrepare && <p className="text-xs text-muted-foreground">{t('guided.selectProfileOrOutput')}</p>}
          </>}
        </form>
      )}

      {(stale || needsRecovery || prepareError || mutation.isError || answer.isError || hostSnapshot.isError || partialConsent.isError) && (
        <div ref={recoveryRef} tabIndex={-1} className="focus:outline-none focus-visible:ring-2 focus-visible:ring-ring">
          <Alert><AlertDescription>
            {stale ? t('guided.stale') : showRecoveryCard && snapshot?.simplifiedRecovery
              ? <GuidedRecoveryCard t={t} recovery={snapshot.simplifiedRecovery} disabled={busy || !connected || !ready}
                onAction={recoveryAction} onApprovePartial={() => void approvePartial()} />
              : recoveryText}
            {errorDetail && (
              <Collapsible open={detailsOpen} onOpenChange={setDetailsOpen} className="mt-2">
                <CollapsibleTrigger asChild>
                  <Button type="button" variant="ghost" size="sm">
                    {detailsOpen ? t('guided.hideErrorDetails') : t('guided.errorDetails')}
                  </Button>
                </CollapsibleTrigger>
                <CollapsibleContent>
                  <p dir="auto" className="mt-1 break-words text-xs text-muted-foreground">{errorDetail}</p>
                </CollapsibleContent>
              </Collapsible>
            )}
          </AlertDescription></Alert>
          {needsStatusRefresh && (
            <Button ref={retryRef} type="button" variant="outline" className="mt-2"
              disabled={hostSnapshot.isFetching} onClick={() => void checkStatus()}>
              {t('guided.checkStatus')}
            </Button>
          )}
          {snapshot?.retryable && (
            <Button ref={needsStatusRefresh ? undefined : retryRef} type="button" variant="outline" className="mt-2"
              disabled={busy || !connected || !ready} onClick={retry}>
              {budget?.status === 'Refused' ? t('guided.retryEstimate') : t('guided.retryReview')}
            </Button>
          )}
        </div>
      )}

      <div className="flex flex-wrap gap-2 border-t border-border pt-2">
        {intent && <Button type="button" variant="outline" disabled={busy}
          onClick={() => mutation.mutate({ kind: 'reset' })}>{t('guided.restart')}</Button>}
        <Button ref={handoffRef} type="button" variant="link" size="sm" disabled={busy} onClick={() => void handoff()}>
          {t('guided.handoff')}
        </Button>
      </div>
    </section>
  );
}
