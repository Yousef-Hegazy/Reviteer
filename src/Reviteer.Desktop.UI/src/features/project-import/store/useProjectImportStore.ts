import { create } from 'zustand';
import { DEFAULT_FIRM_PROFILES } from '@/features/project-import/api/presets';
import {
  createInitialStages,
  deriveOutputPath,
  idleInputReset,
} from '@/features/project-import/store/projectImportHelpers';
import {
  runInputInvalidationEffects,
  type InputInvalidationEffects,
} from '@/features/project-import/store/projectImportEffects';
import { setPreviewOutputPath } from '@/features/project-import/api/previewSessionIpc';
import { useBuildAuthorityStore } from '@/features/project-import/store/useBuildAuthorityStore';
import { createJobActions, isBusy } from '@/features/project-import/store/projectImportJobActions';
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

async function retargetHostOutput(outputPath: string, onFailure: () => void) {
  useBuildAuthorityStore.getState().invalidateReview();
  if (!(await setPreviewOutputPath(outputPath))) onFailure();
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
        if (state.validatedInputKey !== null && state.jobStatus === 'idle') {
          // Output is a build parameter: keep the validated preview and guided answers, re-point the host.
          void retargetHostOutput(outputPath, () => {
            if (get().outputPath !== outputPath) return;
            set({ ...idleInputReset(get().validationRevision) });
            runInputInvalidationEffects({ previewPaths: [state.outputPath, outputPath] });
          });
          return {
            patch: { outputPath, autoRenamedFrom, outputExists, overwriteApprovedPath: null },
          };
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

    ...createJobActions(set, get),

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
