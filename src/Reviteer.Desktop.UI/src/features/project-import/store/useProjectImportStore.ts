import { create } from 'zustand';
import { DEFAULT_FIRM_PROFILES } from '@/features/project-import/api/presets';
import {
  STAGE_ORDER,
  createInitialStages,
  dedupeStrings,
  deriveOutputPath,
  idleInputReset,
  mergeWarningItems,
} from '@/features/project-import/store/projectImportHelpers';
import {
  runInputInvalidationEffects,
  type InputInvalidationEffects,
} from '@/features/project-import/store/projectImportEffects';
import { localBuildStatusPatch, pollSnapshotPatch } from '@/features/project-import/store/projectImportJobReducers';
import type { ProjectImportState } from '@/features/project-import/store/projectImportStateTypes';

export type {
  JobStatus,
  PipelineRunMode,
  ProjectImportState,
} from '@/features/project-import/store/projectImportStateTypes';
export {
  STAGE_ORDER,
  createQueuedCadFile,
  inferDefaultCadRole,
  parseCadKind,
} from '@/features/project-import/store/projectImportHelpers';

function isBusy(state: ProjectImportState): boolean {
  return state.jobStatus === 'running' || state.isStartingJob;
}

function hasActiveInput(state: ProjectImportState): boolean {
  return state.validatedInputKey !== null || state.activeInputKey !== null || state.jobStatus !== 'idle';
}

interface Transition {
  patch: Partial<ProjectImportState>;
  effects?: InputInvalidationEffects;
}

export const useProjectImportStore = create<ProjectImportState>()((set, get) => {
  /** Computes a pure patch, applies it, then runs side effects after `set()` (never inside an updater). */
  const transition = (compute: (state: ProjectImportState) => Transition | null): void => {
    const result = compute(get());
    if (!result) return;
    set(result.patch);
    if (result.effects) runInputInvalidationEffects(result.effects);
  };
  const patchOnly = (compute: (state: ProjectImportState) => Partial<ProjectImportState> | null): void => {
    const patch = compute(get());
    if (patch) set(patch);
  };
  const elapsedSince = (state: ProjectImportState, fallback = 0): number =>
    state.startedAtMs ? Math.max(0, Date.now() - state.startedAtMs) : fallback;

  return {
    activeTab: 'import',
    isCollapsed: false,
    isRulesSheetOpen: false,
    files: [],
    coordinationDecision: null,
    requireCoordinateAlignment: false,
    editingCoordinationFileId: null,
    selectedProfileId: DEFAULT_FIRM_PROFILES[0]?.id ?? '',
    templateOverride: null,
    outputPath: 'output/Reviteer_Model.rvt',
    autoRenamedFrom: null,
    outputExists: false,
    overwriteApprovedPath: null,
    runMode: 'idle',
    activeInputKey: null,
    validatedInputKey: null,
    hostPreviewRevision: null,
    validationRevision: 0,
    importRevision: 0,
    isStartingJob: false,
    jobId: null,
    jobStatus: 'idle',
    percent: 0,
    stages: createInitialStages(),
    warnings: [],
    warningItems: {},
    error: null,
    outcomeKind: null,
    outputFileExistsOnDisk: null,
    revitAvailability: null,
    elapsedMs: 0,
    startedAtMs: null,
    lastResult: null,

    setActiveTab: (activeTab) => set({ activeTab }),
    toggleCollapsed: () => set((state) => ({ isCollapsed: !state.isCollapsed })),
    setRulesSheetOpen: (isRulesSheetOpen) => set({ isRulesSheetOpen }),

    addFiles: (incoming) =>
      transition((state) => {
        if (incoming.length === 0 || isBusy(state)) return null;
        const previousOutputPath = state.outputPath;
        const hadActiveState = state.files.length > 0 || hasActiveInput(state);
        const byPath = new Map(state.files.map((file) => [file.path.toLowerCase(), file]));
        for (const item of incoming) {
          byPath.set(item.path.toLowerCase(), item);
        }
        const files = Array.from(byPath.values());
        const hostSuggested = incoming.find((item) => item.suggestedOutputPath);
        const outputPath = hostSuggested?.suggestedOutputPath ?? deriveOutputPath(files);
        const autoRenamedFrom = hostSuggested?.suggestedOutputPath ? (hostSuggested.autoRenamedFrom ?? null) : null;
        const outputExists = hostSuggested?.suggestedOutputPath ? (hostSuggested.outputExists ?? false) : false;
        return {
          patch: {
            files,
            coordinationDecision: null,
            outputPath,
            autoRenamedFrom,
            outputExists,
            overwriteApprovedPath: null,
            importRevision: state.importRevision + 1,
            ...idleInputReset(state.validationRevision),
          },
          effects: { closeDrawer: true, previewPaths: hadActiveState ? [previousOutputPath, outputPath] : undefined },
        };
      }),

    removeFile: (id) =>
      transition((state) => {
        if (isBusy(state) || !state.files.some((file) => file.id === id)) return null;
        const previousOutputPath = state.outputPath;
        const files = state.files.filter((file) => file.id !== id);
        const outputPath = deriveOutputPath(files);
        return {
          patch: {
            files,
            coordinationDecision: null,
            editingCoordinationFileId:
              files.length === 0 || state.editingCoordinationFileId === id ? null : state.editingCoordinationFileId,
            outputPath,
            autoRenamedFrom: null,
            outputExists: false,
            overwriteApprovedPath: null,
            importRevision: state.importRevision + 1,
            ...idleInputReset(state.validationRevision),
          },
          effects: { closeDrawer: true, previewPaths: [previousOutputPath, outputPath] },
        };
      }),

    setFileRole: (id, cadRole) =>
      transition((state) => {
        if (isBusy(state)) return null;
        const files = state.files.map((file) =>
          file.id === id
            ? {
                ...file,
                cadRole,
                role: cadRole === 'Xref' ? ('xref' as const) : ('primary' as const),
                status: cadRole === 'Xref' ? ('xref' as const) : ('ready' as const),
                coordinationOverride: { ...file.coordinationOverride, role: cadRole },
              }
            : file,
        );
        return {
          patch: {
            files,
            coordinationDecision: null,
            importRevision: state.importRevision + 1,
            ...idleInputReset(state.validationRevision),
          },
          effects: { closeDrawer: true, previewPaths: hasActiveInput(state) ? [state.outputPath] : undefined },
        };
      }),

    setFileCoordination: (id, patch) =>
      transition((state) => {
        if (isBusy(state)) return null;
        const files = state.files.map((file) => {
          if (file.id !== id) return file;
          const nextRole = patch.role ?? file.cadRole;
          return {
            ...file,
            cadRole: nextRole,
            role: nextRole === 'Xref' ? ('xref' as const) : ('primary' as const),
            status: nextRole === 'Xref' ? ('xref' as const) : ('ready' as const),
            coordinationOverride: { ...file.coordinationOverride, ...patch },
          };
        });
        return {
          patch: {
            files,
            coordinationDecision: null,
            importRevision: state.importRevision + 1,
            ...idleInputReset(state.validationRevision),
          },
          effects: { closeDrawer: true, previewPaths: hasActiveInput(state) ? [state.outputPath] : undefined },
        };
      }),

    setCoordinationDecision: (coordinationDecision) => set({ coordinationDecision }),

    setRequireCoordinateAlignment: (requireCoordinateAlignment) =>
      transition((state) => ({
        patch: {
          requireCoordinateAlignment,
          coordinationDecision: null,
          importRevision: state.importRevision + 1,
          ...idleInputReset(state.validationRevision),
        },
        effects: { closeDrawer: true, previewPaths: hasActiveInput(state) ? [state.outputPath] : undefined },
      })),

    setEditingCoordinationFileId: (editingCoordinationFileId) => set({ editingCoordinationFileId }),

    approveOverwrite: () =>
      patchOnly((state) => (isBusy(state) ? null : { overwriteApprovedPath: state.outputPath })),

    setOutputPath: (outputPath, autoRenamedFrom = null, outputExists = false) =>
      transition((state) => {
        if (isBusy(state)) return null;
        if (
          state.outputPath === outputPath &&
          state.autoRenamedFrom === autoRenamedFrom &&
          state.outputExists === outputExists
        ) {
          return null;
        }
        if (state.outputPath === outputPath) {
          return { patch: { autoRenamedFrom, outputExists } };
        }
        return {
          patch: {
            outputPath,
            autoRenamedFrom,
            outputExists,
            overwriteApprovedPath: null,
            importRevision: state.importRevision + 1,
            ...idleInputReset(state.validationRevision),
          },
          effects: { previewPaths: hasActiveInput(state) ? [state.outputPath, outputPath] : undefined },
        };
      }),

    selectTemplate: (templateOverride) =>
      transition((state) => {
        if (state.templateOverride === templateOverride || isBusy(state)) return null;
        return {
          patch: { templateOverride, importRevision: state.importRevision + 1, ...idleInputReset(state.validationRevision) },
          effects: { previewPaths: [state.outputPath] },
        };
      }),

    selectProfile: (selectedProfileId) =>
      transition((state) => {
        if (state.selectedProfileId === selectedProfileId || isBusy(state)) return null;
        const hadActiveState = state.files.length > 0 || hasActiveInput(state);
        return {
          patch: { selectedProfileId, importRevision: state.importRevision + 1, ...idleInputReset(state.validationRevision) },
          effects: { previewPaths: hadActiveState ? [state.outputPath] : undefined },
        };
      }),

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

    cancelValidation: (expectedRevision) =>
      transition((state) => {
        if ((expectedRevision !== undefined && state.validationRevision !== expectedRevision) || isBusy(state)) {
          return null;
        }
        return {
          patch: {
            runMode: 'validation',
            validationRevision: state.validationRevision + 1,
            jobStatus: 'cancelled',
            validatedInputKey: null,
            hostPreviewRevision: null,
            error: null,
            startedAtMs: null,
            elapsedMs: elapsedSince(state, state.elapsedMs),
          },
          effects: {},
        };
      }),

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

    resetProgress: () =>
      transition((state) => ({
        patch: {
          editingCoordinationFileId: null,
          runMode: 'idle',
          activeInputKey: null,
          validatedInputKey: null,
          hostPreviewRevision: null,
          validationRevision: state.validationRevision + 1,
          importRevision: state.importRevision + 1,
          isStartingJob: false,
          jobId: null,
          jobStatus: 'idle',
          percent: 0,
          stages: createInitialStages(),
          warnings: [],
          error: null,
          outcomeKind: null,
          outputFileExistsOnDisk: null,
          revitAvailability: null,
          elapsedMs: 0,
          startedAtMs: null,
          lastResult: null,
        },
        effects: { closeDrawer: true },
      })),
  };
});
