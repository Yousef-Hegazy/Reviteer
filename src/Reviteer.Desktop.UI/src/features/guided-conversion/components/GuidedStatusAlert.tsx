import type { TFunction } from 'i18next';
import { useState, type Ref } from 'react';
import { GuidedRecoveryCard } from '@/features/guided-conversion/components/GuidedRecoveryCard';
import type { GuidedIntentSnapshot, GuidedRecoveryAction } from '@/shared/contracts/generated';
import { Alert, AlertDescription } from '@/shared/ui/alert';
import { Button } from '@/shared/ui/button';
import { Collapsible, CollapsibleContent, CollapsibleTrigger } from '@/shared/ui/collapsible';

interface GuidedStatusAlertProps {
  t: TFunction;
  snapshot: GuidedIntentSnapshot | undefined;
  stale: boolean;
  showRecoveryCard: boolean;
  recoveryText: string;
  errorDetail: string | null | undefined;
  needsStatusRefresh: boolean;
  busy: boolean;
  connected: boolean;
  ready: boolean;
  isFetching: boolean;
  recoveryRef: Ref<HTMLDivElement>;
  retryRef: Ref<HTMLButtonElement>;
  onRecoveryAction: (action: GuidedRecoveryAction) => void;
  canAskAgain?: boolean;
  onApprovePartial: () => void;
  onCheckStatus: () => void;
  onRetry: () => void;
}

/** Stale / recovery / error alert with the status-refresh and retry actions. */
export function GuidedStatusAlert({
  t, snapshot, stale, showRecoveryCard, recoveryText, errorDetail, needsStatusRefresh, busy, connected, ready,
  isFetching, recoveryRef, retryRef, onRecoveryAction, canAskAgain, onApprovePartial, onCheckStatus, onRetry,
}: GuidedStatusAlertProps) {
  const [detailsOpen, setDetailsOpen] = useState(false);
  const budget = snapshot?.budget;
  return (
    <div ref={recoveryRef} tabIndex={-1} className="focus:outline-none focus-visible:ring-2 focus-visible:ring-ring">
      <Alert><AlertDescription>
        {stale ? t('guided.stale') : showRecoveryCard && snapshot?.simplifiedRecovery
          ? <GuidedRecoveryCard t={t} recovery={snapshot.simplifiedRecovery} disabled={busy || !connected || !ready}
            onAction={onRecoveryAction} onApprovePartial={onApprovePartial} />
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
          disabled={isFetching} onClick={onCheckStatus}>
          {t('guided.checkStatus')}
        </Button>
      )}
      {canAskAgain && (
        <Button ref={needsStatusRefresh ? undefined : retryRef} type="button" variant="outline" className="mt-2"
          disabled={busy || !connected || !ready} onClick={onRetry}>
          {t('guided.askAgain')}
        </Button>
      )}
      {snapshot?.retryable && (
        <Button ref={needsStatusRefresh ? undefined : retryRef} type="button" variant="outline" className="mt-2"
          disabled={busy || !connected || !ready} onClick={onRetry}>
          {budget?.status === 'Refused' ? t('guided.retryEstimate') : t('guided.retryReview')}
        </Button>
      )}
    </div>
  );
}
