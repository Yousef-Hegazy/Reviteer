import type { TFunction } from 'i18next';
import type { Ref } from 'react';
import { CheckCircle2, TriangleAlert } from 'lucide-react';
import { useGuidedSession } from '@/features/guided-conversion/api/useGuidedQuestions';
import { useBrowseOutputMutation } from '@/features/project-import/api/useConversionPipeline';
import { useBuildAuthority } from '@/features/project-import/api/useBuildAuthority';
import { useBuildAuthorityStore } from '@/features/project-import/store/useBuildAuthorityStore';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import type { GuidedBuildPlanSummary as BuildPlan } from '@/shared/contracts/generated';
import { useShellStore } from '@/shared/stores/useShellStore';
import { Button } from '@/shared/ui/button';

function plural(plan: BuildPlan, t: TFunction) {
  return t('guided.readyCounts', {
    buildable: plan.buildableGeometryCount,
    defaulted: plan.defaultedItemCount,
    excluded: plan.excludedElementCount,
  });
}

/** S4a: Ready to build, inline in the chat. Reuses the same build-authority hooks as the Advanced drawer. */
export function GuidedReadyCard({ t, plan, inputKey, connected, ready, busy, buttonRef, onAdvanced }: {
  inputKey: string | null | undefined;
  t: TFunction;
  plan: BuildPlan;
  connected: boolean;
  ready: boolean;
  busy: boolean;
  buttonRef?: Ref<HTMLButtonElement>;
  onAdvanced: () => void;
}) {
  const intentId = useGuidedSession((s) => s.intent?.id);
  const outputPath = useProjectImportStore((s) => s.outputPath);
  const jobStatus = useProjectImportStore((s) => s.jobStatus);
  const isStartingJob = useProjectImportStore((s) => s.isStartingJob);
  const importError = useProjectImportStore((s) => s.error);
  const review = useBuildAuthorityStore((s) => s.review);
  const browse = useBrowseOutputMutation();
  const { start, review: reviewMutation } = useBuildAuthority();
  const submitting = isStartingJob || start.isPending || jobStatus === 'running' || jobStatus === 'validating';
  const exists = Boolean(review?.outputExists && !review.overwriteApproved) || importError === 'OUTPUT_FILE_EXISTS';
  const canBuild = Boolean(connected && ready && inputKey && intentId && !submitting && !busy && !exists);

  function build(overwriteExisting = false) {
    if (!inputKey || !intentId) return;
    start.mutate({ intentId, inputKey, overwriteExisting }, {
      onError: (error) => {
        if (error instanceof Error && error.message.startsWith('REVALIDATION_REQUIRED:')) {
          reviewMutation.mutate({ intentId, inputKey });
        }
      },
    });
  }

  const buildFailed = start.isError && !exists;
  return (
    <section aria-labelledby="guided-ready-title" data-testid="guided-ready-card"
      className="space-y-3 rounded-lg border border-border bg-card p-3 text-sm shadow-sm">
      <h3 id="guided-ready-title" className="font-semibold">{t('guided.readyTitle')}</h3>
      <p className="font-medium">{plural(plan, t)}</p>
      <div className="space-y-2 rounded-md border border-border p-2">
        <div className="flex items-center justify-between gap-2">
          <bdi className="min-w-0 truncate font-mono text-xs" title={outputPath}>{outputPath || t('guided.noOutput')}</bdi>
          <Button type="button" variant="link" size="xs" className="shrink-0"
            disabled={browse.isPending || submitting} onClick={() => browse.mutate(outputPath)}>
            {t('guided.changeOutput')}
          </Button>
        </div>
        {exists && (
          <div className="space-y-1.5">
            <p className="flex items-center gap-1 text-xs text-status-amber">
              <TriangleAlert className="size-3.5" aria-hidden="true" />{t('guided.outputExists')}
            </p>
            <div className="flex gap-2">
              <Button type="button" size="xs" variant="outline" disabled={!connected || !ready || submitting}
                onClick={() => build(true)}>{t('guided.replaceOutput')}</Button>
              <Button type="button" size="xs" variant="outline" disabled={browse.isPending || submitting}
                onClick={() => browse.mutate(outputPath)}>{t('guided.saveAsNew')}</Button>
            </div>
          </div>
        )}
      </div>
      {buildFailed && importError && importError !== 'OUTPUT_FILE_EXISTS' && (
        <p role="alert" className="text-xs text-status-red">{t('guided.buildStartFailed')}</p>
      )}
      <div className="flex flex-wrap items-center gap-3">
        <Button ref={buttonRef} type="button" disabled={!canBuild} onClick={() => build()}>
          {t('guided.buildInRevit')}
        </Button>
        <Button type="button" variant="link" size="sm" onClick={onAdvanced}>{t('guided.handoff')}</Button>
      </div>
    </section>
  );
}

/** S4c: Model saved. */
export function GuidedSavedCard({ t, path }: { t: TFunction; path: string | undefined }) {
  const setActiveView = useShellStore((s) => s.setActiveView);
  return (
    <section aria-labelledby="guided-saved-title" data-testid="guided-saved-card"
      className="space-y-2 rounded-lg border border-status-green-border bg-status-green-bg p-3 text-sm">
      <h3 id="guided-saved-title" className="flex items-center gap-1.5 font-semibold">
        <CheckCircle2 className="size-4" aria-hidden="true" />{t('guided.modelSavedTitle')}
      </h3>
      <p className="break-all rounded-md border border-border bg-card p-2 font-mono text-xs"><bdi>{path}</bdi></p>
      <Button type="button" variant="outline" size="sm" onClick={() => setActiveView('reports')}>
        {t('guided.viewReport')}
      </Button>
    </section>
  );
}
