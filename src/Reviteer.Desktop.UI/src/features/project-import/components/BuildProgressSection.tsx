import { useEffect } from 'react';
import {
  AlertCircle,
  AlertTriangle,
  Clock,
  XCircle,
} from 'lucide-react';
import { useTranslation } from 'react-i18next';
import {
  useRevitStatus,
} from '@/features/health-shell/api/useRevitStatus';
import {
  useBrowseOutputMutation,
  useCancelConversionMutation,
  useCancelValidationMutation,
  useOpenInRevitMutation,
} from '@/features/project-import/api/useConversionPipeline';
import { useCancelLocalBuildMutation, useReopenLocalBuildQaMutation } from '@/features/project-import/api/useBuildAuthority';
import { BuildCompletedSummary } from '@/features/project-import/components/BuildCompletedSummary';
import { BuildStageList } from '@/features/project-import/components/BuildStageList';
import { RevitConnectionGuide } from '@/features/project-import/components/RevitConnectionGuide';
import { NoMappedLayersAlert } from '@/features/project-import/components/NoMappedLayersAlert';
import { OutputPickerErrorAlert } from '@/features/project-import/components/OutputPickerErrorAlert';
import { useBuildAuthorityStore } from '@/features/project-import/store/useBuildAuthorityStore';
import { WarningSummary } from '@/features/project-import/components/WarningSummary';
import { countWarningsByCode } from '@/features/project-import/warningGroups';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import { isNativeHost } from '@/shared/bridge/photinoBridge';
import { Alert, AlertDescription } from '@/shared/ui/alert';
import { Button } from '@/shared/ui/button';
import { cn } from '@/shared/ui/cn';
import { Progress } from '@/shared/ui/progress';

function formatElapsed(elapsedMs: number): string {
  const totalSeconds = Math.max(0, Math.floor(elapsedMs / 1000));
  const minutes = Math.floor(totalSeconds / 60);
  const seconds = totalSeconds % 60;
  return `${String(minutes).padStart(2, '0')}:${String(seconds).padStart(2, '0')}`;
}

export function BuildProgressSection({ onRetry, onRetryValidate, compact = false }: {
  onRetry?: () => void;
  onRetryValidate?: () => void;
  compact?: boolean;
}) {
  const { t } = useTranslation();
  const jobId = useProjectImportStore((s) => s.jobId);
  const jobStatus = useProjectImportStore((s) => s.jobStatus);
  const runMode = useProjectImportStore((s) => s.runMode);
  const percent = useProjectImportStore((s) => s.percent);
  const stages = useProjectImportStore((s) => s.stages);
  const warnings = useProjectImportStore((s) => s.warnings);
  const warningItems = useProjectImportStore((s) => s.warningItems);
  const error = useProjectImportStore((s) => s.error);
  const outputPath = useProjectImportStore((s) => s.outputPath);
  const outputFileExistsOnDisk = useProjectImportStore((s) => s.outputFileExistsOnDisk);
  const jobRevitAvailability = useProjectImportStore((s) => s.revitAvailability);
  const elapsedMs = useProjectImportStore((s) => s.elapsedMs);
  const lastResult = useProjectImportStore((s) => s.lastResult);
  const localBuildStatus = useBuildAuthorityStore((s) => s.status);
  const localBuildReview = useBuildAuthorityStore((s) => s.review);
  const acceptedLocalBuild = useBuildAuthorityStore((s) => s.accepted);

  const localCancelMutation = useCancelLocalBuildMutation();
  const reopenQaMutation = useReopenLocalBuildQaMutation();
  const legacyCancelMutation = useCancelConversionMutation();
  const cancelMutation = acceptedLocalBuild?.jobId === jobId ? localCancelMutation : legacyCancelMutation;
  const cancelValidationMutation = useCancelValidationMutation();
  const openInRevitMutation = useOpenInRevitMutation();
  const browseOutputMutation = useBrowseOutputMutation();
  const resetBrowseOutput = browseOutputMutation.reset;

  useEffect(() => {
    resetBrowseOutput();
  }, [outputPath, resetBrowseOutput]);
  const revit = useRevitStatus();
  const revitInfo = revit.data ?? jobRevitAvailability;
  const unmappedCount = countWarningsByCode(warnings, warningItems, 'unmapped_layer');
  const unhostedOpeningCount = countWarningsByCode(warnings, warningItems, 'unhosted_opening');

  if (jobStatus === 'idle') {
    return null;
  }

  const isValidationMode =
    runMode === 'validation' || jobStatus === 'validating' || jobStatus === 'validated';

  const passes = lastResult?.build.passes ?? (localBuildStatus?.committedCounts ?? []).map((count) => ({
    passName: count.passName,
    plannedCount: count.plannedCount,
    createdCount: count.createdCount,
    skippedCount: count.skippedCount,
  }));
  const activePasses = passes.filter(
    (p) => p.plannedCount > 0 || p.createdCount > 0 || p.skippedCount > 0,
  );
  const localOutcome = localBuildStatus?.outcomeKind.toLowerCase() ?? '';
  const localSucceeded = Boolean(localBuildStatus) && jobStatus === 'completed' && !/fail|error/.test(localOutcome);
  const buildSucceeded = Boolean(lastResult?.build.succeeded) || localSucceeded;
  const isPartialBuild =
    jobStatus === 'completed' &&
    buildSucceeded &&
    (lastResult?.build.outcome === 'Partial' || localOutcome.includes('partial') || (localBuildStatus?.totalSkipped ?? 0) > 0 ||
      passes.some((p) => p.skippedCount > 0) ||
      unmappedCount > 0 ||
      unhostedOpeningCount > 0);
  const isUsableBuild =
    jobStatus === 'completed' && buildSucceeded && !isPartialBuild;

  const statusDotClass =
    isUsableBuild
      ? 'bg-status-green'
      : isPartialBuild || jobStatus === 'unknown'
        ? 'bg-status-amber'
        : jobStatus === 'validated'
          ? warnings.length > 0
            ? 'bg-status-amber'
            : 'bg-primary'
          : jobStatus === 'failed' || jobStatus === 'cancelled'
            ? 'bg-status-red'
            : 'bg-primary';

  return (
    <section
      className="min-w-0 space-y-2.5 rounded-lg border border-border bg-muted p-3"
      aria-label={isValidationMode ? t('projectImport.validationTitle') : t('projectImport.progressTitle')}
    >
      <div className="flex items-center justify-between gap-2">
        <div className="flex items-center gap-1.5">
          <span className={cn('size-2 rounded-full', statusDotClass)} aria-hidden="true" />
          <h3 className="text-xs font-semibold text-foreground">
            {compact && jobStatus === 'validated' ? t('guided.checkComplete') :
              isValidationMode ? t('projectImport.validationTitle') : t('projectImport.progressTitle')}
          </h3>
        </div>
        {(!compact || jobStatus === 'validating' || jobStatus === 'running') && (
          <span className="font-mono text-xs font-semibold tabular-nums text-primary">{percent}%</span>
        )}
      </div>

      {jobStatus === 'validating' && (
        <p className="text-xs text-muted-foreground">{t('projectImport.validatingStatus')}</p>
      )}
      {jobStatus === 'cancelled' && isValidationMode && (
        <div className="flex items-center justify-between gap-2 text-xs">
          <p className="text-muted-foreground">{t('projectImport.validationCancelledStatus')}</p>
          {onRetryValidate && (
            <Button type="button" variant="outline" size="xs" onClick={onRetryValidate}>
              {t('projectImport.retryValidate')}
            </Button>
          )}
        </div>
      )}
      {!compact && jobStatus === 'validated' && (
        <p className="text-xs font-medium text-foreground">
          {t('projectImport.validationCompleteStatus')}
        </p>
      )}
      {jobStatus === 'validated' && localBuildReview?.hasPartialContent && (
        <Alert className="min-w-0 border-status-amber-border bg-status-amber-bg px-2.5 py-2 text-status-amber">
          <AlertTriangle className="size-3.5 shrink-0" aria-hidden="true" />
          <AlertDescription className="min-w-0 text-xs text-status-amber">
            {t('projectImport.partialExportApprovalRequired')}
          </AlertDescription>
        </Alert>
      )}
      {jobStatus === 'completed' && buildSucceeded && (
        <BuildCompletedSummary
          isPartialBuild={isPartialBuild}
          outputRvtPath={lastResult?.build.outputRvtPath}
          outputAvailable={Boolean(localBuildStatus?.outputAvailable)}
          outputPath={outputPath}
          isLocalBuild={acceptedLocalBuild?.jobId === jobId}
          openInRevitMutation={openInRevitMutation}
          reopenQaMutation={reopenQaMutation}
        />
      )}

      {jobStatus === 'unknown' && (
        <Alert className="min-w-0 border-status-amber-border bg-status-amber-bg px-2.5 py-2 text-status-amber">
          <AlertTriangle className="size-3.5 shrink-0" aria-hidden="true" />
          <AlertDescription className="min-w-0 space-y-1 text-xs text-status-amber">
            <p className="font-semibold">{t('projectImport.buildUnknownStatus')}</p>
            <p className="whitespace-normal break-words">
              {error === 'REVIT_OUTCOME_DISCONNECTED'
                ? t('projectImport.buildUnknownDisconnected')
                : t('projectImport.buildUnknownTimeout')}
            </p>
            <p className="whitespace-normal break-words font-mono text-xs">
              {outputFileExistsOnDisk
                ? t('projectImport.buildUnknownFilePresent', { path: outputPath })
                : t('projectImport.buildUnknownFileAbsent', { path: outputPath })}
            </p>
          </AlertDescription>
        </Alert>
      )}

      {activePasses.length > 0 && (
        <div className="space-y-1 rounded-md border border-border bg-card p-2 text-xs">
          <p className="font-semibold text-foreground">{t('projectImport.categoryCountsTitle')}</p>
          <ul className="space-y-1">
            {activePasses.map((pass) => (
              <li key={pass.passName} className="flex items-center justify-between gap-2 tabular-nums">
                <span className="text-muted-foreground">
                  {t(`projectImport.categories.${pass.passName}`, { defaultValue: pass.passName })}
                </span>
                <span className="font-mono text-xs">
                  <span className="text-foreground">{pass.createdCount}/{pass.plannedCount}</span>
                  {pass.skippedCount > 0 && (
                    <span className="ms-1.5 text-status-amber">
                      ({t('projectImport.skippedCount', { count: pass.skippedCount })})
                    </span>
                  )}
                </span>
              </li>
            ))}
          </ul>
        </div>
      )}

      {(!compact || jobStatus === 'validating' || jobStatus === 'running') && (
        <Progress value={percent} className="h-1.5" />
      )}

      {!compact && <BuildStageList stages={stages} />}

      <WarningSummary warnings={warnings} items={warningItems} />

      {error === 'REVIT_NOT_CONNECTED' && (
        <RevitConnectionGuide
          revitInfo={revitInfo}
          onRecheck={async () => Boolean((await revit.refetch()).data?.connected)}
          onRetry={onRetry}
        />
      )}
      {error === 'OUTPUT_FILE_EXISTS' && (
        <Alert variant="destructive" className="min-w-0 border-status-red-border bg-status-red-bg px-2.5 py-2">
          <AlertCircle className="size-3.5 shrink-0" aria-hidden="true" />
          <AlertDescription className="min-w-0 space-y-2 text-xs">
            <p className="whitespace-normal break-words">{t('projectImport.outputExistsError')}</p>
            {isNativeHost() && (
              <Button
                type="button"
                variant="outline"
                size="xs"
                disabled={browseOutputMutation.isPending}
                onClick={() => browseOutputMutation.mutate(outputPath)}
              >
                {t('projectImport.changeOutput')}
              </Button>
            )}
            {browseOutputMutation.isError && (
              <OutputPickerErrorAlert
                error={browseOutputMutation.error}
                disabled={browseOutputMutation.isPending}
                onRetry={() => browseOutputMutation.mutate(outputPath)}
              />
            )}
          </AlertDescription>
        </Alert>
      )}
      {error === 'NO_MAPPED_ELEMENTS' && <NoMappedLayersAlert />}
      {jobStatus !== 'unknown' && error && error !== 'REVIT_NOT_CONNECTED' && error !== 'NO_MAPPED_ELEMENTS' && error !== 'OUTPUT_FILE_EXISTS' && (
        <Alert variant="destructive" className="min-w-0 border-status-red-border bg-status-red-bg px-2.5 py-2">
          <AlertCircle className="size-3.5 shrink-0" aria-hidden="true" />
          <AlertDescription className="min-w-0 whitespace-normal break-words text-xs">{error}</AlertDescription>
        </Alert>
      )}

      <div className="flex items-center justify-between border-t border-border pt-2">
        <div>
          {((jobStatus === 'running' && jobId) || jobStatus === 'validating') && (
            <Button
              type="button"
              variant="ghost"
              size="xs"
              className="h-auto px-1.5 py-0.5 text-status-red"
              disabled={cancelMutation.isPending || cancelValidationMutation.isPending}
              onClick={() => {
                if (jobStatus === 'validating') {
                  cancelValidationMutation.mutate();
                } else if (jobId) {
                  cancelMutation.mutate(jobId);
                }
              }}
            >
              <XCircle className="size-3" aria-hidden="true" />
              <span>{t('projectImport.cancel')}</span>
            </Button>
          )}
          {jobStatus === 'failed' && isValidationMode && onRetryValidate && (
            <Button
              type="button"
              variant="outline"
              size="xs"
              className="h-auto px-2 py-0.5 text-xs"
              onClick={onRetryValidate}
            >
              {t('projectImport.retryValidate')}
            </Button>
          )}
        </div>
        <div className="flex items-center gap-1 font-mono text-xs tabular-nums text-muted-foreground">
          <Clock className="size-3" aria-hidden="true" />
          <span>{t('projectImport.elapsed', { time: formatElapsed(elapsedMs) })}</span>
        </div>
      </div>
    </section>
  );
}
