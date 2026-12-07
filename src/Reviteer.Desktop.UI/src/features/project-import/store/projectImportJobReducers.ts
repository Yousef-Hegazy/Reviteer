import type { LocalBuildStatusResult } from '@/shared/contracts/generated';
import type { ConversionJobSnapshot } from '@/features/project-import/types';
import type { ProjectImportState } from '@/features/project-import/store/projectImportStateTypes';
import {
  advanceStages,
  dedupeStrings,
  localJobStatus,
  localOutcomeKind,
  mergeWarningItems,
  summarizeErrors,
} from '@/features/project-import/store/projectImportHelpers';

type Patch = Partial<ProjectImportState>;

/** Pure reducer: folds a host poll snapshot into a state patch (null when the snapshot is stale). */
export function pollSnapshotPatch(
  state: ProjectImportState,
  snapshot: ConversionJobSnapshot,
  nowMs: number,
): Patch | null {
  if (state.jobStatus !== 'running' || state.jobId !== snapshot.id) {
    return null;
  }
  const latestProgress = snapshot.progress[snapshot.progress.length - 1];
  const combinedWarnings = dedupeStrings([
    ...state.warnings,
    ...(snapshot.result?.warnings ?? []),
    ...(snapshot.result?.build.warnings ?? []),
  ]);

  const hasSkippedBuildElements =
    snapshot.result?.build.outcome === 'Partial' ||
    (snapshot.result?.build.passes?.some((p) => p.skippedCount > 0) ?? false);

  let nextStages = state.stages;
  for (const evt of snapshot.progress) {
    nextStages = advanceStages(nextStages, evt.stage, combinedWarnings.length > 0, snapshot.status, hasSkippedBuildElements);
  }
  if (snapshot.progress.length === 0 && snapshot.status !== 'running') {
    nextStages = advanceStages(nextStages, '', combinedWarnings.length > 0, snapshot.status, hasSkippedBuildElements);
  }

  const nextPercent =
    snapshot.status === 'completed' ? 100 : (latestProgress?.percent ?? state.percent);

  const isTerminal = snapshot.status !== 'running';
  const buildError = summarizeErrors(snapshot.result?.build.errors ?? []);
  const requiresRevalidation = snapshot.error?.startsWith('REVALIDATION_REQUIRED:') === true;
  const validatedInputKey = requiresRevalidation
    ? null
    : snapshot.status === 'failed' && snapshot.error === 'NO_MAPPED_ELEMENTS'
      ? (state.activeInputKey ?? state.validatedInputKey)
      : state.validatedInputKey;

  return {
    runMode: 'build',
    jobId: isTerminal ? null : state.jobId,
    jobStatus: snapshot.status,
    percent: nextPercent,
    stages: nextStages,
    warnings: combinedWarnings,
    warningItems: mergeWarningItems(state.warningItems, snapshot.result?.warningItems),
    error: snapshot.error ?? buildError ?? state.error,
    outcomeKind: snapshot.outcomeKind ?? state.outcomeKind,
    outputFileExistsOnDisk: snapshot.outputFileExistsOnDisk ?? state.outputFileExistsOnDisk,
    revitAvailability: snapshot.revitAvailability ?? state.revitAvailability,
    validatedInputKey,
    lastResult: snapshot.result ?? state.lastResult,
    elapsedMs: state.startedAtMs ? Math.max(0, nowMs - state.startedAtMs) : state.elapsedMs,
    startedAtMs: isTerminal ? null : state.startedAtMs,
  };
}

/** Pure reducer: folds a local-build status result into a state patch (null when stale). */
export function localBuildStatusPatch(
  state: ProjectImportState,
  snapshot: LocalBuildStatusResult,
  nowMs: number,
): Patch | null {
  if (state.jobStatus !== 'running' || state.jobId !== snapshot.jobId) return null;
  const status = localJobStatus(snapshot.status);
  const terminal = status === 'completed' || status === 'failed' || status === 'cancelled';
  const skipped = snapshot.totalSkipped > 0;
  const localWarnings = dedupeStrings([...state.warnings, ...snapshot.warnings]);
  const progressStage = status === 'completed' ? 'Complete' : snapshot.currentStage ?? '';
  return {
    jobId: terminal ? null : state.jobId,
    jobStatus: status,
    isStartingJob: false,
    percent: status === 'completed' ? 100 : Math.max(0, Math.min(100, snapshot.progressPercent)),
    stages: advanceStages(state.stages, progressStage, localWarnings.length > 0, status, skipped),
    warnings: localWarnings,
    warningItems: mergeWarningItems(state.warningItems, snapshot.warningItems),
    error: summarizeErrors(snapshot.errors) ?? state.error,
    outcomeKind: localOutcomeKind(snapshot.outcomeKind),
    outputFileExistsOnDisk: snapshot.outputFileExistsOnDisk ?? state.outputFileExistsOnDisk,
    elapsedMs: state.startedAtMs ? Math.max(0, nowMs - state.startedAtMs) : state.elapsedMs,
    startedAtMs: terminal ? null : state.startedAtMs,
  };
}
