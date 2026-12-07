import type { TFunction } from 'i18next';
import { useEffect, useRef, type Ref } from 'react';
import { CheckCircle2 } from 'lucide-react';
import { claimFreeOutput, fileNameOf, useFreeOutput } from '@/features/guided-conversion/api/useFreeOutput';
import { useGuidedSession } from '@/features/guided-conversion/api/useGuidedQuestions';
import { useBrowseOutputMutation } from '@/features/project-import/api/useConversionPipeline';
import { useBuildAuthority } from '@/features/project-import/api/useBuildAuthority';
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
export function GuidedReadyCard({ t, plan, inputKey, connected, ready, busy, buttonRef, autoStart, onAutoStart }: {
  inputKey: string | null | undefined;
  t: TFunction;
  plan: BuildPlan;
  connected: boolean;
  ready: boolean;
  busy: boolean;
  buttonRef?: Ref<HTMLButtonElement>;
  /** Start the build as soon as it is possible (the user already chose "Build what is ready"). */
  autoStart?: boolean;
  onAutoStart?: () => void;
}) {
  const intentId = useGuidedSession((s) => s.intent?.id);
  const outputPath = useProjectImportStore((s) => s.outputPath);
  const jobStatus = useProjectImportStore((s) => s.jobStatus);
  const isStartingJob = useProjectImportStore((s) => s.isStartingJob);
  const importError = useProjectImportStore((s) => s.error);
  const browse = useBrowseOutputMutation();
  const freeOutput = useFreeOutput(outputPath);
  const { start, review: reviewMutation } = useBuildAuthority();
  const submitting = isStartingJob || start.isPending || jobStatus === 'running' || jobStatus === 'validating';
  const canBuild = Boolean(connected && ready && inputKey && intentId && !submitting && !busy);
  const savingAs = freeOutput.data?.outputPath ?? outputPath;

  async function build(attempt = 0): Promise<void> {
    if (!inputKey || !intentId) return;
    // Never prompt and never overwrite: the next free readable name is claimed right before the build.
    try {
      await claimFreeOutput(outputPath);
    } catch {
      // The build below reports a path the host cannot use.
    }
    start.mutate({ intentId, inputKey }, {
      onError: (error) => {
        if (error instanceof Error && error.message.startsWith('REVALIDATION_REQUIRED:')) {
          reviewMutation.mutate({ intentId, inputKey });
        } else if (error instanceof Error && error.message.startsWith('OVERWRITE_APPROVAL_REQUIRED') && attempt < 2) {
          // Another file took the name in the meantime: pick the next free one and try again.
          void build(attempt + 1);
        }
      },
    });
  }

  const autoStarted = useRef(false);
  useEffect(() => {
    if (!autoStart || !canBuild || autoStarted.current) return;
    autoStarted.current = true;
    onAutoStart?.();
    void build();
  });

  const buildFailed = start.isError && Boolean(importError) && importError !== 'OUTPUT_FILE_EXISTS';
  return (
    <section aria-labelledby="guided-ready-title" data-testid="guided-ready-card"
      className="space-y-3 rounded-lg border border-border bg-card p-3 text-sm shadow-sm">
      <h3 id="guided-ready-title" className="font-semibold">{t('guided.readyTitle')}</h3>
      <p className="font-medium">{plural(plan, t)}</p>
      <div className="flex items-center justify-between gap-2 rounded-md border border-border p-2">
        <span className="min-w-0 truncate text-xs" title={savingAs}>
          {savingAs ? t('guided.savingAs', { name: fileNameOf(savingAs) }) : t('guided.noOutput')}
        </span>
        <Button type="button" variant="link" size="xs" className="shrink-0"
          disabled={browse.isPending || submitting} onClick={() => browse.mutate(outputPath)}>
          {t('guided.changeOutput')}
        </Button>
      </div>
      {buildFailed && (
        <p role="alert" className="text-xs text-status-red">{t('guided.buildStartFailed')}</p>
      )}
      <div className="flex flex-wrap items-center gap-3">
        <Button ref={buttonRef} type="button" disabled={!canBuild} onClick={() => void build()}>
          {t('guided.buildInRevit')}
        </Button>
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
