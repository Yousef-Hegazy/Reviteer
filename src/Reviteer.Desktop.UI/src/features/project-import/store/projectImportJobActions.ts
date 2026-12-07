import {
  STAGE_ORDER,
  createInitialStages,
  dedupeStrings,
  mergeWarningItems,
} from '@/features/project-import/store/projectImportHelpers';
import { runInputInvalidationEffects } from '@/features/project-import/store/projectImportEffects';
import { localBuildStatusPatch, pollSnapshotPatch } from '@/features/project-import/store/projectImportJobReducers';
import type { ProjectImportState } from '@/features/project-import/store/projectImportStateTypes';

type Set = (partial: Partial<ProjectImportState> | ((state: ProjectImportState) => Partial<ProjectImportState>)) => void;
type Get = () => ProjectImportState;

export function isBusy(state: ProjectImportState): boolean {
  return state.jobStatus === 'running' || state.isStartingJob;
}

type JobActionKeys =
  | 'startValidation' | 'finishValidation' | 'failValidation' | 'cancelValidation' | 'setHostPreviewRevision'
  | 'beginJobStart' | 'startJob' | 'applyPollSnapshot' | 'applyLocalBuildStatus' | 'markCancelled'
  | 'failJobStart' | 'tickElapsed' | 'clearUnmappedWarnings';

/** Validation / build job lifecycle actions (no input-invalidation side effects except cancelValidation). */
export function createJobActions(set: Set, get: Get): Pick<ProjectImportState, JobActionKeys> {
  const patchOnly = (compute: (state: ProjectImportState) => Partial<ProjectImportState> | null): void => {
    const patch = compute(get());
    if (patch) set(patch);
  };
  const elapsedSince = (state: ProjectImportState, fallback = 0): number =>
    state.startedAtMs ? Math.max(0, Date.now() - state.startedAtMs) : fallback;

  return {
  startValidation: (inputKey = null) =>
    set((state) => ({
      runMode: 'validation',
      activeInputKey: inputKey,
      validatedInputKey: null,
      hostPreviewRevision: null,
      validationRevision: state.validationRevision + 1,
      isStartingJob: false,
      jobId: null,
      jobStatus: 'validating',
      percent: 0,
      stages: createInitialStages(),
      warnings: [],
      error: null,
      elapsedMs: 0,
      startedAtMs: Date.now(),
      lastResult: null,
    })),

  finishValidation: (outcome, inputKey, expectedRevision) =>
    patchOnly((state) => {
      if ((expectedRevision !== undefined && state.validationRevision !== expectedRevision) || isBusy(state)) {
        return null;
      }
      return {
        runMode: 'validation',
        jobStatus: outcome.valid ? 'validated' : 'failed',
        percent: outcome.valid ? 75 : state.percent,
        stages: STAGE_ORDER.map((id) => ({
          id,
          state:
            id === 'RevitBridge'
              ? 'pending'
              : outcome.valid
                ? id === 'Enrichment' && outcome.warnings.length > 0
                  ? 'warning'
                  : 'completed'
                : 'failed',
        })),
        warnings: dedupeStrings(outcome.warnings),
        warningItems: mergeWarningItems({}, outcome.warningItems),
        error: outcome.errors[0] ?? null,
        coordinationDecision: outcome.coordination ?? state.coordinationDecision,
        validatedInputKey: outcome.valid ? (inputKey ?? state.activeInputKey) : null,
        reviewedFingerprint: outcome.valid ? outcome.fingerprint : undefined,
        hostPreviewRevision: outcome.valid ? (outcome.revision ?? state.hostPreviewRevision) : null,
        elapsedMs: elapsedSince(state),
        startedAtMs: null,
      };
    }),

  failValidation: (message, expectedRevision) =>
    patchOnly((state) => {
      if ((expectedRevision !== undefined && state.validationRevision !== expectedRevision) || isBusy(state)) {
        return null;
      }
      return {
        runMode: 'validation',
        jobStatus: 'failed',
        error: message,
        validatedInputKey: null,
        hostPreviewRevision: null,
        startedAtMs: null,
        elapsedMs: elapsedSince(state),
      };
    }),

  cancelValidation: (expectedRevision) => {
    const state = get();
    if ((expectedRevision !== undefined && state.validationRevision !== expectedRevision) || isBusy(state)) {
      return;
    }
    set({
      runMode: 'validation',
      validationRevision: state.validationRevision + 1,
      jobStatus: 'cancelled',
      validatedInputKey: null,
      hostPreviewRevision: null,
      error: null,
      startedAtMs: null,
      elapsedMs: elapsedSince(state, state.elapsedMs),
    });
    runInputInvalidationEffects({});
  },

  setHostPreviewRevision: (hostPreviewRevision, warnings, expectedValidationRevision, reviewedFingerprint) =>
    patchOnly((state) => {
      if (expectedValidationRevision !== undefined && state.validationRevision !== expectedValidationRevision) {
        return null;
      }
      return {
        hostPreviewRevision,
        warnings: warnings ? dedupeStrings(warnings) : state.warnings,
        ...(reviewedFingerprint !== undefined ? { reviewedFingerprint } : {}),
      };
    }),

  beginJobStart: () => set({ isStartingJob: true, error: null }),

  startJob: (jobId, nowMs = Date.now(), inputKey) =>
    set((state) => ({
      runMode: 'build',
      activeInputKey: inputKey ?? state.activeInputKey,
      isStartingJob: false,
      jobId,
      jobStatus: 'running',
      percent: 0,
      stages: STAGE_ORDER.map((id, index) => ({ id, state: index === 0 ? 'running' : 'pending' })),
      warnings: [],
      error: null,
      elapsedMs: 0,
      startedAtMs: nowMs,
      lastResult: null,
    })),

  applyPollSnapshot: (snapshot, nowMs = Date.now()) =>
    patchOnly((state) => pollSnapshotPatch(state, snapshot, nowMs)),

  applyLocalBuildStatus: (snapshot, nowMs = Date.now()) =>
    patchOnly((state) => localBuildStatusPatch(state, snapshot, nowMs)),

  markCancelled: () =>
    set((state) => ({
      isStartingJob: false,
      jobId: null,
      jobStatus: 'cancelled',
      startedAtMs: null,
      elapsedMs: elapsedSince(state, state.elapsedMs),
    })),

  failJobStart: (message) =>
    set({
      runMode: 'build',
      isStartingJob: false,
      jobId: null,
      jobStatus: 'failed',
      error: message,
      startedAtMs: null,
    }),

  tickElapsed: (nowMs) =>
    patchOnly((state) => (state.startedAtMs === null ? null : { elapsedMs: Math.max(0, nowMs - state.startedAtMs) })),

  clearUnmappedWarnings: (layers) =>
    set((state) => {
      const resolved = new Set(layers.map((layer) => `unmapped layer: ${layer.trim().toLowerCase()}`));
      const warnings = state.warnings.filter((warning) => !resolved.has(warning.trim().toLowerCase()));
      return {
        warnings,
        error: state.error === 'NO_MAPPED_ELEMENTS' ? null : state.error,
      };
    }),
  };
}
