import { useEffect } from 'react';
import {
  AlertCircle,
  AlertTriangle,
  Check,
  ChevronDown,
  Clock,
  ExternalLink,
  Loader2,
  XCircle,
} from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { usePreflightStore } from '@/features/preflight-exceptions/store/usePreflightStore';
import {
  useLaunchRevitMutation,
  useRegisterRevitAddinMutation,
  useRevitStatus,
} from '@/features/health-shell/api/useRevitStatus';
import {
  useBrowseOutputMutation,
  useCancelConversionMutation,
  useCancelValidationMutation,
  useOpenInRevitMutation,
} from '@/features/project-import/api/useConversionPipeline';
import { useCancelLocalBuildMutation, useReopenLocalBuildQaMutation } from '@/features/project-import/api/useBuildAuthority';
import { NoMappedLayersAlert } from '@/features/project-import/components/NoMappedLayersAlert';
import { OutputPickerErrorAlert } from '@/features/project-import/components/OutputPickerErrorAlert';
import { useBuildAuthorityStore } from '@/features/project-import/store/useBuildAuthorityStore';
import { Badge } from '@/shared/ui/badge';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import { isNativeHost } from '@/shared/bridge/photinoBridge';
import type { PipelineStageItem } from '@/features/project-import/types';
import { Alert, AlertDescription } from '@/shared/ui/alert';
import { Button } from '@/shared/ui/button';
import { cn } from '@/shared/ui/cn';
import { Collapsible, CollapsibleContent, CollapsibleTrigger } from '@/shared/ui/collapsible';
import { Progress } from '@/shared/ui/progress';

function formatElapsed(elapsedMs: number): string {
  const totalSeconds = Math.max(0, Math.floor(elapsedMs / 1000));
  const minutes = Math.floor(totalSeconds / 60);
  const seconds = totalSeconds % 60;
  return `${String(minutes).padStart(2, '0')}:${String(seconds).padStart(2, '0')}`;
}

function StageMarker({ state }: { state: PipelineStageItem['state'] }) {
  if (state === 'completed') {
    return (
      <span className="flex size-4 shrink-0 items-center justify-center rounded-full bg-status-green text-primary-foreground">
        <Check className="size-2.5" aria-hidden="true" />
      </span>
    );
  }
  if (state === 'warning') {
    return (
      <span className="flex size-4 shrink-0 items-center justify-center rounded-full bg-status-amber text-primary-foreground">
        <AlertTriangle className="size-2.5" aria-hidden="true" />
      </span>
    );
  }
  if (state === 'failed') {
    return (
      <span className="flex size-4 shrink-0 items-center justify-center rounded-full bg-status-red text-primary-foreground">
        <XCircle className="size-2.5" aria-hidden="true" />
      </span>
    );
  }
  if (state === 'running') {
    return (
      <span className="flex size-4 shrink-0 items-center justify-center rounded-full bg-primary text-primary-foreground">
        <Loader2 className="size-2.5 animate-spin" aria-hidden="true" />
      </span>
    );
  }
  return <span className="size-4 shrink-0 rounded-full border border-border bg-card" />;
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
  const launchRevitMutation = useLaunchRevitMutation();
  const registerAddinMutation = useRegisterRevitAddinMutation();

  useEffect(() => {
    resetBrowseOutput();
  }, [outputPath, resetBrowseOutput]);
  const revit = useRevitStatus();
  const revitInfo = revit.data ?? jobRevitAvailability;
  const revitVersion = revitInfo?.preferredVersion ?? '2027';
  const unmapped = warnings.filter(w => w.startsWith('Unmapped layer:'));
  const unhostedOpenings = warnings.filter(w => w.startsWith('Unhosted opening:'));
  const remainingWarnings = warnings.filter(w => !w.startsWith('Unmapped layer:') && !w.startsWith('Unhosted opening:'));
  const defaultedWarnings = remainingWarnings.filter((warning) => /\b(default(?:ed)?|assumption)\b/i.test(warning));
  const otherWarnings = remainingWarnings.filter((warning) => !defaultedWarnings.includes(warning));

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
      unmapped.length > 0 ||
      unhostedOpenings.length > 0);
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

  const warningDetails = (
    <div className="space-y-2">
      {unmapped.length > 0 && (
        <section className="space-y-1.5 rounded-md border border-status-amber-border bg-card p-2">
          <h4 className="font-semibold">{t('projectImport.layerMappingsHeading')} ({unmapped.length})</h4>
          <ul className="space-y-1">
            {unmapped.map((warning) => <li key={warning} className="whitespace-normal break-words"><bdi dir="auto">{warning}</bdi></li>)}
          </ul>
          <Button
            type="button"
            variant="outline"
            size="xs"
            className="h-auto max-w-full whitespace-normal break-words py-1 text-start"
            onClick={() => usePreflightStore.getState().setDrawerOpen(true)}
          >
            {t('preflight.reviewLayers', { count: unmapped.length })}
          </Button>
        </section>
      )}
      {unhostedOpenings.length > 0 && (
        <section className="space-y-1 rounded-md border border-status-amber-border bg-card p-2">
          <h4 className="font-semibold">{t('projectImport.warningGroupUnhosted', {
            count: unhostedOpenings.length,
            defaultValue: `Unhosted openings (${unhostedOpenings.length})`,
          })}</h4>
          <p className="whitespace-normal break-words">
            {t('projectImport.unhostedOpeningsSummary', { count: unhostedOpenings.length })}
          </p>
        </section>
      )}
      {defaultedWarnings.length > 0 && (
        <section className="space-y-1 rounded-md border border-status-amber-border bg-card p-2">
          <h4 className="font-semibold">{t('projectImport.defaultsHeading')} ({defaultedWarnings.length})</h4>
          <ul className="space-y-1">
            {defaultedWarnings.map((warning) => <li key={warning} className="whitespace-normal break-words"><bdi dir="auto">{warning}</bdi></li>)}
          </ul>
        </section>
      )}
      {otherWarnings.length > 0 && (
        <section className="space-y-1 rounded-md border border-status-amber-border bg-card p-2">
          <h4 className="font-semibold">{t('projectImport.warningGroupOther', {
            count: otherWarnings.length,
            defaultValue: `Other notes (${otherWarnings.length})`,
          })}</h4>
          <ul className="space-y-1">
            {otherWarnings.map((warning) => <li key={warning} className="whitespace-normal break-words"><bdi dir="auto">{warning}</bdi></li>)}
          </ul>
        </section>
      )}
    </div>
  );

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
            {t('projectImport.partialExportApprovalRequired', {
              defaultValue: 'Some content is unresolved. Accept & Build will explicitly approve a partial export for this reviewed revision.',
            })}
          </AlertDescription>
        </Alert>
      )}
      {jobStatus === 'completed' && buildSucceeded && (
        <div className="space-y-1.5 text-xs">
          <div className="flex flex-wrap items-center gap-1.5">
            <p className={cn('font-medium', isPartialBuild ? 'text-status-amber' : 'text-status-green')}>
              {isPartialBuild ? t('projectImport.buildPartialStatus') : t('projectImport.buildSuccessStatus')}
            </p>
            {isPartialBuild && (
              <Badge
                variant="outline"
                data-testid="build-outcome-partial-badge"
                className="border-status-amber-border bg-status-amber-bg text-[10px] text-status-amber"
              >
                {t('preflight.regions.partialBadge')}
              </Badge>
            )}
          </div>
          {(lastResult?.build.outputRvtPath || localBuildStatus?.outputAvailable) && (
            <div className="space-y-1.5">
              <p className="truncate font-mono text-xs text-muted-foreground" title={lastResult?.build.outputRvtPath ?? outputPath}>
                {t('projectImport.buildOutputPath', { path: lastResult?.build.outputRvtPath ?? outputPath })}
              </p>
              <Button
                type="button"
                variant="outline"
                size="xs"
                className="w-full justify-center gap-1.5 text-xs"
                disabled={openInRevitMutation.isPending || reopenQaMutation.isPending}
                onClick={() => {
                  if (acceptedLocalBuild?.jobId === jobId) reopenQaMutation.mutate();
                  else if (lastResult?.build.outputRvtPath) openInRevitMutation.mutate(lastResult.build.outputRvtPath);
                }}
              >
                <ExternalLink className="size-3" aria-hidden="true" />
                <span>
                  {reopenQaMutation.isPending || openInRevitMutation.isPending
                    ? t('projectImport.openingInRevit')
                    : t('projectImport.openInRevit')}
                </span>
              </Button>
              {openInRevitMutation.isSuccess && openInRevitMutation.data?.activeViewName && (
                <p className="text-xs text-status-green">
                  {t('projectImport.openedInView', { view: openInRevitMutation.data.activeViewName })}
                </p>
              )}
              {openInRevitMutation.isError && (
                <p className="text-xs text-status-red">
                  {openInRevitMutation.error instanceof Error
                    ? openInRevitMutation.error.message
                    : t('projectImport.openInRevitFailed')}
                </p>
              )}
              {reopenQaMutation.isSuccess && (
                <p className="text-xs text-status-green">
                  {reopenQaMutation.data.opened
                    ? t('qaReport.reopenedStatus', { defaultValue: 'The saved model was reopened and checked.' })
                    : t('qaReport.reopenUnavailable', { defaultValue: 'The saved model could not be reopened for QA.' })}
                </p>
              )}
              {reopenQaMutation.isError && (
                <p role="alert" className="text-xs text-status-red">
                  {reopenQaMutation.error instanceof Error
                    ? reopenQaMutation.error.message
                    : t('qaReport.reopenUnavailable', { defaultValue: 'Reopened QA is unavailable.' })}
                </p>
              )}
            </div>
          )}
        </div>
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
            <p className="whitespace-normal break-words font-mono text-[11px]">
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

      {!compact && <ul className="space-y-2">
        {stages.map((stage) => (
          <li key={stage.id} className="flex items-start gap-2">
            <div className="pt-0.5">
              <StageMarker state={stage.state} />
            </div>
            <div className="min-w-0">
              <p
                className={cn(
                  'text-xs font-medium leading-tight',
                  stage.state === 'running' ? 'text-primary' : 'text-foreground',
                )}
              >
                {t(`projectImport.stages.${stage.id}`)}
              </p>
              {stage.detail && (
                <p className="truncate font-mono text-xs text-muted-foreground">{stage.detail}</p>
              )}
            </div>
          </li>
        ))}
      </ul>}

      {warnings.length > 0 && (
        <Collapsible className="rounded-md border border-status-amber-border bg-status-amber-bg text-status-amber">
          <CollapsibleTrigger asChild>
            <Button type="button" variant="ghost" size="sm"
              className="group h-auto w-full justify-start whitespace-normal px-2 py-1.5 text-start text-xs text-status-amber">
              <AlertTriangle className="size-3.5 shrink-0" aria-hidden="true" />
              <span className="min-w-0 flex-1">{t('guided.warningCount', { count: warnings.length })}</span>
              <ChevronDown className="size-3.5 shrink-0 group-data-[state=open]:rotate-180" aria-hidden="true" />
            </Button>
          </CollapsibleTrigger>
          <CollapsibleContent className="border-t border-status-amber-border p-2 text-xs">
            <div role="region" aria-label={t('guided.warningDetails')} tabIndex={0}
              className="max-h-32 space-y-2 overflow-y-auto overscroll-contain focus-visible:outline-ring">
              {warningDetails}
            </div>
          </CollapsibleContent>
        </Collapsible>
      )}

      {error === 'REVIT_NOT_CONNECTED' && <div className="min-w-0 space-y-2 rounded-md border bg-card p-3 text-xs">
        {revitInfo?.state === 'addin_not_registered' || revitInfo?.state === 'addin_assembly_missing' ? (
          <>
            <h4 className="font-semibold">{t('revit.guideAddinMissingTitle')}</h4>
            <p className="text-muted-foreground">{t('revit.guideAddinMissingBody', { version: revitVersion })}</p>
          </>
        ) : revitInfo?.state === 'revit_running_addin_unresponsive' ? (
          <>
            <h4 className="font-semibold">{t('revit.guideUnresponsiveTitle')}</h4>
            <p className="text-muted-foreground">{t('revit.guideUnresponsiveBody')}</p>
          </>
        ) : revitInfo?.state === 'revit_not_installed' ? (
          <>
            <h4 className="font-semibold">{t('revit.guideNotInstalledTitle')}</h4>
            <p className="text-muted-foreground">{t('revit.guideNotInstalledBody')}</p>
          </>
        ) : revitInfo?.state === 'revit_not_running' && revitInfo?.addinRegistered ? (
          <>
            <h4 className="font-semibold">{t('revit.guideNotRunningTitle', { version: revitVersion })}</h4>
            <p className="text-muted-foreground">{t('revit.guideNotRunningBody', { version: revitVersion })}</p>
          </>
        ) : (
          <>
            <h4 className="font-semibold">{t('revit.guideTitle')}</h4>
            <ol className="list-decimal space-y-1 ps-4"><li>{t('revit.step1')}</li><li>{t('revit.step2')}</li><li>{t('revit.step3')}</li></ol>
          </>
        )}
        <div className="flex flex-wrap gap-1.5">
          {isNativeHost() && (revitInfo?.state === 'revit_not_running' && revitInfo?.addinRegistered) && (
            <Button
              type="button"
              size="xs"
              disabled={launchRevitMutation.isPending}
              onClick={() => launchRevitMutation.mutate()}
            >
              {launchRevitMutation.isPending
                ? t('revit.launchingRevit')
                : t('revit.launchRevit', { version: revitVersion })}
            </Button>
          )}
          {isNativeHost() && (revitInfo?.state === 'addin_not_registered' || revitInfo?.state === 'addin_assembly_missing') && !revitInfo?.revitRunning && (
            <Button
              type="button"
              size="xs"
              disabled={registerAddinMutation.isPending}
              onClick={() => registerAddinMutation.mutate()}
            >
              {registerAddinMutation.isPending
                ? t('revit.registeringAddin')
                : t('revit.registerAddin')}
            </Button>
          )}
          <Button type="button" size="xs" variant="outline" onClick={() => { void revit.refetch().then(result => { if (result.data?.connected) onRetry?.(); }); }}>{t('revit.retry')}</Button>
        </div>
        {(launchRevitMutation.isError || registerAddinMutation.isError) && (
          <p className="text-xs text-status-red">
            {(launchRevitMutation.error ?? registerAddinMutation.error) instanceof Error
              ? (launchRevitMutation.error ?? registerAddinMutation.error)?.message
              : ''}
          </p>
        )}
        <details><summary>{t('revit.troubleshooting')}</summary><code className="break-all">scripts/register-revit-dev.ps1 -Register -RevitVersion {revitVersion}</code></details>
      </div>}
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
