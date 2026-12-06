import type { TFunction } from 'i18next';
import type {
  GuidedRecoveryAction, GuidedRecoveryBlockerKind, GuidedSimplifiedRecovery,
} from '@/shared/contracts/generated';
import { Button } from '@/shared/ui/button';

interface GuidedRecoveryCardProps {
  t: TFunction;
  recovery: GuidedSimplifiedRecovery;
  disabled: boolean;
  onAction: (action: GuidedRecoveryAction) => void;
}

const BLOCKER_KEYS: Record<GuidedRecoveryBlockerKind, string> = {
  NoBuildableGeometry: 'guided.recovery.noBuildableGeometry',
  MissingMapping: 'guided.recovery.missingMapping',
  MissingEvidence: 'guided.recovery.missingEvidence',
  VerificationPending: 'guided.recovery.verificationPending',
  MappingReview: 'guided.recovery.mappingReview',
  ExcludedContent: 'guided.recovery.excludedContent',
  BuildPlanUnavailable: 'guided.recovery.buildPlanUnavailable',
  PreviewChanged: 'guided.recovery.previewChanged',
};

const ACTION_KEYS: Record<GuidedRecoveryAction, string> = {
  ConfirmMapping: 'guided.recovery.actionConfirmMapping',
  ProvideVerifiedInformation: 'guided.recovery.actionProvideInfo',
  RecheckDrawing: 'guided.recovery.actionRecheck',
};

export function GuidedRecoveryCard({ t, recovery, disabled, onAction }: GuidedRecoveryCardProps) {
  const blocker = recovery.firstBlocker;
  const partial = recovery.partialExportProposal;
  return (
    <div className="space-y-2 text-sm" data-testid="guided-recovery-card">
      {recovery.questionLimitReached && <p>{t('guided.recovery.questionLimit')}</p>}
      {blocker ? (
        <>
          <p>{t(BLOCKER_KEYS[blocker.kind], {
            layer: blocker.cadLayerName ?? t('guided.recovery.unnamedLayer'),
            category: blocker.suggestedCategory ?? t('guided.recovery.unknownCategory'),
          })}</p>
          {blocker.verificationTask && <p className="text-muted-foreground">{blocker.verificationTask}</p>}
          <Button type="button" variant="outline" disabled={disabled} onClick={() => onAction(blocker.nextAction)}>
            {t(ACTION_KEYS[blocker.nextAction])}
          </Button>
        </>
      ) : (
        !recovery.questionLimitReached && <p>{t('guided.needsAdvanced')}</p>
      )}
      {partial?.hasPartialContent && (
        <p className="text-muted-foreground">
          {t('guided.recovery.partialProposal', {
            built: partial.buildableGeometryCount,
            excluded: partial.excludedElementCount,
          })}
        </p>
      )}
    </div>
  );
}
