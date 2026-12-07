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
  onApprovePartial?: () => void;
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

export function GuidedRecoveryCard({ t, recovery, disabled, onAction, onApprovePartial }:GuidedRecoveryCardProps) {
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
          <Button type="button" disabled={disabled} onClick={() => onAction(blocker.nextAction)}>
            {t(ACTION_KEYS[blocker.nextAction])}
          </Button>
        </>
      ) : partial?.hasPartialContent && partial.buildableGeometryCount > 0 && onApprovePartial ? (
        // Nothing is left to decide: what is excluded is content Revit cannot use. Another AI turn cannot change that,
        // so offering one only loops (and costs); the only action is building what is ready.
        <p>{t('guided.recovery.readyToBuild')}</p>
      ) : (
        <>
          {!recovery.questionLimitReached && <p>{t('guided.recovery.stuck')}</p>}
          <Button type="button" variant={partial?.hasPartialContent ? 'outline' : 'default'} disabled={disabled}
            onClick={() => onAction('ConfirmMapping')}>
            {t(ACTION_KEYS.ConfirmMapping)}
          </Button>
        </>
      )}
      {partial?.hasPartialContent && (
        <div className="space-y-2" data-testid="guided-partial-export">
          <p className="text-muted-foreground">
            {t('guided.recovery.partialProposal', {
              built: partial.buildableGeometryCount,
              excluded: partial.excludedElementCount,
            })}
          </p>
          {onApprovePartial && partial.buildableGeometryCount > 0 && (
            <Button type="button" variant={blocker ? 'outline' : 'default'} disabled={disabled}
              onClick={onApprovePartial}>
              {t('guided.recovery.actionPartialExport')}
            </Button>
          )}
        </div>
      )}
    </div>
  );
}
