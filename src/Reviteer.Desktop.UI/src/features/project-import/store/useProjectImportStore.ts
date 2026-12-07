import { create } from 'zustand';
import { usePreflightStore } from '@/features/preflight-exceptions/store/usePreflightStore';
import { clearConversionPreview } from '@/features/project-import/api/previewSessionIpc';
import { DEFAULT_FIRM_PROFILES } from '@/features/project-import/api/presets';
import { useViewportStore } from '@/features/viewport-3d/store/useViewportStore';
import type { RevitAvailabilityStatus } from '@/features/health-shell/api/useRevitStatus';
import type { CadCoordinationDecision, CadFileRole, ConversionWarning, LocalBuildStatusResult } from '@/shared/contracts/generated';
import type {
  CadFileCoordinationPatch,
  CadFileKind,
  ConversionJobSnapshot,
  ConversionOutcomeKind,
  ConversionResultPayload,
  PipelineStageId,
  PipelineStageItem,
  QueuedCadFile,
  SidebarTab,
  ValidationOutcome,
} from '@/features/project-import/types';

export type JobStatus =
  | 'idle'
  | 'validating'
  | 'validated'
  | 'running'
  | 'completed'
  | 'cancelled'
  | 'failed'
  | 'unknown';

export type PipelineRunMode = 'idle' | 'validation' | 'build';

export const STAGE_ORDER: readonly PipelineStageId[] = [
  'Ingestion',
  'Geometry',
  'Enrichment',
  'RevitBridge',
];

function createInitialStages(): PipelineStageItem[] {
  return STAGE_ORDER.map((id) => ({ id, state: 'pending' }));
}

function idleInputReset(validationRevision: number) {
  return {
    runMode: 'idle' as const,
    activeInputKey: null,
    validatedInputKey: null,
    hostPreviewRevision: null as number | null,
    validationRevision: validationRevision + 1,
    isStartingJob: false,
    jobId: null,
    jobStatus: 'idle' as const,
    percent: 0,
    stages: createInitialStages(),
    warnings: [] as string[],
    warningItems: {} as Record<string, ConversionWarning>,
    error: null,
    outcomeKind: null as ConversionOutcomeKind | null,
    outputFileExistsOnDisk: null as boolean | null,
    revitAvailability: null as RevitAvailabilityStatus | null,
    elapsedMs: 0,
    startedAtMs: null,
    lastResult: null,
  };
}

function mergeWarningItems(
  current: Record<string, ConversionWarning>,
  items: readonly ConversionWarning[] | null | undefined,
): Record<string, ConversionWarning> {
  if (!items || items.length === 0) return current;
  const next = { ...current };
  for (const item of items) next[item.message.trim()] = item;
  return next;
}

function dedupeStrings(items: readonly string[]): string[] {
  return Array.from(new Set(items.map((item) => item.trim()).filter(Boolean)));
}

function summarizeErrors(items: readonly string[]): string | null {
  const counts = new Map<string, number>();
  for (const raw of items) {
    const trimmed = raw.trim();
    if (!trimmed) continue;
    counts.set(trimmed, (counts.get(trimmed) ?? 0) + 1);
  }
  if (counts.size === 0) return null;
  return Array.from(counts.entries())
    .map(([msg, count]) => (count > 1 ? `${msg} (${count} total)` : msg))
    .join('; ');
}

function localJobStatus(status: string): ConversionJobSnapshot['status'] {
  const value = status.toLowerCase();
  if (value.includes('cancel')) return 'cancelled';
  if (value.includes('fail') || value.includes('error')) return 'failed';
  if (value.includes('complete') || value.includes('success') || value === 'partial') return 'completed';
  if (value.includes('running') || value.includes('progress') || value === 'queued' || value === 'accepted') return 'running';
  return 'unknown';
}

function localOutcomeKind(outcome: string): ConversionOutcomeKind {
  const value = outcome.toLowerCase();
  if (value.includes('partial')) return 'partial';
  if (value.includes('cancel')) return 'cancelled';
  if (value.includes('fail') || value.includes('error')) return 'confirmed_failure';
  if (value.includes('success') || value.includes('succeed') || value === 'completed') return 'succeeded';
  if (value.includes('running') || value.includes('progress') || value === 'queued' || value === 'accepted') return 'running';
  return 'unknown';
}

function deriveOutputPath(files: readonly QueuedCadFile[]): string {
  const primary = files.find((f) => f.role === 'primary') ?? files[0];
  if (!primary) {
    return 'output/Reviteer_Model.rvt';
  }
  const stem = primary.name.replace(/\.(dwg|dxf)$/i, '');
  const separator = Math.max(primary.path.lastIndexOf('\\'), primary.path.lastIndexOf('/'));
  if (separator >= 0 && /^(?:[A-Za-z]:[\\/])/.test(primary.path)) {
    return `${primary.path.slice(0, separator + 1)}${stem}.rvt`;
  }
  return `output/${stem}.rvt`;
}

export function parseCadKind(fileName: string): CadFileKind | null {
  const lower = fileName.toLowerCase();
  if (lower.endsWith('.dwg')) {
    return 'dwg';
  }
  if (lower.endsWith('.dxf')) {
    return 'dxf';
  }
  return null;
}

export function inferDefaultCadRole(fileName: string, isFirst = false): CadFileRole {
  const lower = fileName.toLowerCase();
  if (/xref/.test(lower)) return 'Xref';
  if (/survey|site/.test(lower)) return 'SiteSurvey';
  if (/elev/.test(lower)) return 'Elevation';
  if (/sect/.test(lower)) return 'Section';
  if (/detail/.test(lower)) return 'Detail';
  if (/ref|legend/.test(lower)) return 'Reference';
  return isFirst ? 'PrimaryPlan' : 'FloorPlan';
}

export function createQueuedCadFile(
  file: Pick<QueuedCadFile, 'name' | 'path' | 'sizeBytes'> &
    Partial<Pick<QueuedCadFile, 'detail' | 'suggestedOutputPath' | 'autoRenamedFrom' | 'outputExists' | 'cadRole'>>,
): QueuedCadFile | null {
  const kind = parseCadKind(file.name);
  if (!kind) {
    return null;
  }
  const isXref = file.cadRole ? file.cadRole === 'Xref' : /xref/i.test(file.name);
  return {
    id: `${file.path.toLowerCase()}::${file.sizeBytes}`,
    name: file.name,
    path: file.path,
    sizeBytes: file.sizeBytes,
    kind,
    role: isXref ? 'xref' : 'primary',
    cadRole: file.cadRole ?? (isXref ? 'Xref' : undefined),
    detail: file.detail,
    status: isXref ? 'xref' : 'ready',
    suggestedOutputPath: file.suggestedOutputPath,
    autoRenamedFrom: file.autoRenamedFrom,
    outputExists: file.outputExists,
  };
}

export interface ProjectImportState {
  activeTab: SidebarTab;
  isCollapsed: boolean;
  isRulesSheetOpen: boolean;
  files: QueuedCadFile[];
  coordinationDecision: CadCoordinationDecision | null;
  requireCoordinateAlignment: boolean;
  editingCoordinationFileId: string | null;
  selectedProfileId: string;
  templateOverride: string | null;
  outputPath: string;
  autoRenamedFrom: string | null;
  /** True when a model already exists at `outputPath` (CORE-01: ask instead of silently renaming). */
  outputExists: boolean;
  /** Output path the user explicitly approved overwriting. */
  overwriteApprovedPath: string | null;
  runMode: PipelineRunMode;
  activeInputKey: string | null;
  validatedInputKey: string | null;
  reviewedFingerprint?: string;
  hostPreviewRevision: number | null;
  validationRevision: number;
  importRevision: number;
  isStartingJob: boolean;
  jobId: string | null;
  jobStatus: JobStatus;
  percent: number;
  stages: PipelineStageItem[];
  warnings: string[];
  /** Host-classified warnings keyed by trimmed message; the UI groups and localizes by `code`. */
  warningItems: Record<string, ConversionWarning>;
  error: string | null;
  outcomeKind: ConversionOutcomeKind | null;
  outputFileExistsOnDisk: boolean | null;
  revitAvailability: RevitAvailabilityStatus | null;
  elapsedMs: number;
  startedAtMs: number | null;
  lastResult: ConversionResultPayload | null;
  setActiveTab: (tab: SidebarTab) => void;
  toggleCollapsed: () => void;
  setRulesSheetOpen: (open: boolean) => void;
  addFiles: (incoming: readonly QueuedCadFile[]) => void;
  removeFile: (id: string) => void;
  setFileRole: (id: string, cadRole: CadFileRole) => void;
  setFileCoordination: (id: string, patch: Partial<CadFileCoordinationPatch>) => void;
  setCoordinationDecision: (decision: CadCoordinationDecision | null) => void;
  setRequireCoordinateAlignment: (require: boolean) => void;
  setEditingCoordinationFileId: (id: string | null) => void;
  setOutputPath: (outputPath: string, autoRenamedFrom?: string | null, outputExists?: boolean) => void;
  approveOverwrite: () => void;
  selectProfile: (profileId: string) => void;
  selectTemplate: (templateOverride: string | null) => void;
  startValidation: (inputKey?: string | null) => void;
  finishValidation: (outcome: ValidationOutcome, inputKey?: string | null, expectedRevision?: number) => void;
  failValidation: (message: string, expectedRevision?: number) => void;
  cancelValidation: (expectedRevision?: number) => void;
  setHostPreviewRevision: (
    hostPreviewRevision: number | null,
    warnings?: readonly string[],
    expectedValidationRevision?: number,
    reviewedFingerprint?: string,
  ) => void;
  beginJobStart: () => void;
  startJob: (jobId: string, nowMs?: number, inputKey?: string | null) => void;
  applyPollSnapshot: (snapshot: ConversionJobSnapshot, nowMs?: number) => void;
  applyLocalBuildStatus: (snapshot: LocalBuildStatusResult, nowMs?: number) => void;
  markCancelled: () => void;
  failJobStart: (message: string) => void;
  tickElapsed: (nowMs: number) => void;
  clearUnmappedWarnings: (layers: readonly string[]) => void;
  resetProgress: () => void;
}

function advanceStages(
  current: readonly PipelineStageItem[],
  progressStage: string,
  hasWarnings: boolean,
  finalStatus: ConversionJobSnapshot['status'],
  hasSkippedBuildElements = false,
): PipelineStageItem[] {
  const next = current.map((s) => ({ ...s }));
  const stageIndex = STAGE_ORDER.indexOf(progressStage as PipelineStageId);

  if (progressStage === 'Complete' || finalStatus === 'completed') {
    return next.map((stage) => ({
      ...stage,
      state:
        stage.id === 'Enrichment' && hasWarnings
          ? 'warning'
          : stage.id === 'RevitBridge' && hasSkippedBuildElements
            ? 'warning'
            : 'completed',
    }));
  }

  if (stageIndex >= 0) {
    for (let i = 0; i < next.length; i += 1) {
      if (i < stageIndex) {
        next[i].state = next[i].id === 'Enrichment' && hasWarnings ? 'warning' : 'completed';
      } else if (i === stageIndex) {
        next[i].state =
          finalStatus === 'failed'
            ? 'failed'
            : finalStatus === 'unknown'
              ? 'warning'
              : 'running';
      }
    }
  } else if (finalStatus === 'failed' || finalStatus === 'unknown') {
    const runningIdx = next.findIndex((s) => s.state === 'running');
    const targetIdx = runningIdx >= 0 ? runningIdx : 0;
    next[targetIdx].state = finalStatus === 'unknown' ? 'warning' : 'failed';
  }

  return next;
}

export const useProjectImportStore = create<ProjectImportState>()((set) => ({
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
    set((state) => {
      if (incoming.length === 0 || state.jobStatus === 'running' || state.isStartingJob) {
        return state;
      }
      const previousOutputPath = state.outputPath;
      const hadActiveState =
        state.files.length > 0 ||
        state.validatedInputKey !== null ||
        state.activeInputKey !== null ||
        state.jobStatus !== 'idle';
      const byPath = new Map(state.files.map((file) => [file.path.toLowerCase(), file]));
      for (const item of incoming) {
        byPath.set(item.path.toLowerCase(), item);
      }
      const files = Array.from(byPath.values());
      const hostSuggested = incoming.find((item) => item.suggestedOutputPath);
      const outputPath = hostSuggested?.suggestedOutputPath ?? deriveOutputPath(files);
      const autoRenamedFrom = hostSuggested?.suggestedOutputPath
        ? (hostSuggested.autoRenamedFrom ?? null)
        : null;
      const outputExists = hostSuggested?.suggestedOutputPath
        ? (hostSuggested.outputExists ?? false)
        : false;
      useViewportStore.getState().clearPreviewState();
      usePreflightStore.getState().clearTemporaryMappings();
      usePreflightStore.getState().setDrawerOpen(false);
      if (hadActiveState) {
        void clearConversionPreview([previousOutputPath, outputPath]);
      }
      return {
        files,
        coordinationDecision: null,
        outputPath,
        autoRenamedFrom,
        outputExists,
        overwriteApprovedPath: null,
        importRevision: state.importRevision + 1,
        ...idleInputReset(state.validationRevision),
      };
    }),

  removeFile: (id) =>
    set((state) => {
      if (state.jobStatus === 'running' || state.isStartingJob) {
        return state;
      }
      if (!state.files.some((file) => file.id === id)) {
        return state;
      }
      const previousOutputPath = state.outputPath;
      const files = state.files.filter((file) => file.id !== id);
      const outputPath = deriveOutputPath(files);
      useViewportStore.getState().clearPreviewState();
      usePreflightStore.getState().clearTemporaryMappings();
      usePreflightStore.getState().setDrawerOpen(false);
      void clearConversionPreview([previousOutputPath, outputPath]);
      return {
        files,
        coordinationDecision: null,
        editingCoordinationFileId:
          files.length === 0 || state.editingCoordinationFileId === id
            ? null
            : state.editingCoordinationFileId,
        outputPath,
        autoRenamedFrom: null,
        outputExists: false,
        overwriteApprovedPath: null,
        importRevision: state.importRevision + 1,
        ...idleInputReset(state.validationRevision),
      };
    }),

  setFileRole: (id, cadRole) =>
    set((state) => {
      if (state.jobStatus === 'running' || state.isStartingJob) {
        return state;
      }
      const hadActiveState =
        state.validatedInputKey !== null ||
        state.activeInputKey !== null ||
        state.jobStatus !== 'idle';
      const files = state.files.map((file) =>
        file.id === id
          ? {
              ...file,
              cadRole,
              role: cadRole === 'Xref' ? ('xref' as const) : ('primary' as const),
              status: cadRole === 'Xref' ? ('xref' as const) : ('ready' as const),
              coordinationOverride: {
                ...file.coordinationOverride,
                role: cadRole,
              },
            }
          : file,
      );
      useViewportStore.getState().clearPreviewState();
      usePreflightStore.getState().clearTemporaryMappings();
      usePreflightStore.getState().setDrawerOpen(false);
      if (hadActiveState) {
        void clearConversionPreview([state.outputPath]);
      }
      return {
        files,
        coordinationDecision: null,
        importRevision: state.importRevision + 1,
        ...idleInputReset(state.validationRevision),
      };
    }),

  setFileCoordination: (id, patch) =>
    set((state) => {
      if (state.jobStatus === 'running' || state.isStartingJob) {
        return state;
      }
      const hadActiveState =
        state.validatedInputKey !== null ||
        state.activeInputKey !== null ||
        state.jobStatus !== 'idle';
      const files = state.files.map((file) => {
        if (file.id !== id) return file;
        const nextRole = patch.role ?? file.cadRole;
        return {
          ...file,
          cadRole: nextRole,
          role: nextRole === 'Xref' ? ('xref' as const) : ('primary' as const),
          status: nextRole === 'Xref' ? ('xref' as const) : ('ready' as const),
          coordinationOverride: {
            ...file.coordinationOverride,
            ...patch,
          },
        };
      });
      useViewportStore.getState().clearPreviewState();
      usePreflightStore.getState().clearTemporaryMappings();
      usePreflightStore.getState().setDrawerOpen(false);
      if (hadActiveState) {
        void clearConversionPreview([state.outputPath]);
      }
      return {
        files,
        coordinationDecision: null,
        importRevision: state.importRevision + 1,
        ...idleInputReset(state.validationRevision),
      };
    }),

  setCoordinationDecision: (coordinationDecision) => set({ coordinationDecision }),

  setRequireCoordinateAlignment: (requireCoordinateAlignment) =>
    set((state) => {
      const hadActiveState =
        state.validatedInputKey !== null ||
        state.activeInputKey !== null ||
        state.jobStatus !== 'idle';
      useViewportStore.getState().clearPreviewState();
      usePreflightStore.getState().clearTemporaryMappings();
      usePreflightStore.getState().setDrawerOpen(false);
      if (hadActiveState) {
        void clearConversionPreview([state.outputPath]);
      }
      return {
        requireCoordinateAlignment,
        coordinationDecision: null,
        importRevision: state.importRevision + 1,
        ...idleInputReset(state.validationRevision),
      };
    }),

  setEditingCoordinationFileId: (editingCoordinationFileId) => set({ editingCoordinationFileId }),

  approveOverwrite: () =>
    set((state) =>
      state.jobStatus === 'running' || state.isStartingJob
        ? state
        : { overwriteApprovedPath: state.outputPath },
    ),

  setOutputPath: (outputPath, autoRenamedFrom = null, outputExists = false) =>
    set((state) => {
      if (state.jobStatus === 'running' || state.isStartingJob) {
        return state;
      }
      if (
        state.outputPath === outputPath &&
        state.autoRenamedFrom === autoRenamedFrom &&
        state.outputExists === outputExists
      ) {
        return state;
      }
      const pathChanged = state.outputPath !== outputPath;
      if (!pathChanged) {
        return { autoRenamedFrom, outputExists };
      }
      const hadActiveState =
        state.validatedInputKey !== null ||
        state.activeInputKey !== null ||
        state.jobStatus !== 'idle';
      useViewportStore.getState().clearPreviewState();
      usePreflightStore.getState().clearTemporaryMappings();
      if (hadActiveState) {
        void clearConversionPreview([state.outputPath, outputPath]);
      }
      return {
        outputPath,
        autoRenamedFrom,
        outputExists,
        overwriteApprovedPath: null,
        importRevision: state.importRevision + 1,
        ...idleInputReset(state.validationRevision),
      };
    }),

  selectTemplate: (templateOverride) => set((state) => {
    if (state.templateOverride === templateOverride || state.jobStatus === 'running' || state.isStartingJob) return state;
    useViewportStore.getState().clearPreviewState();
    usePreflightStore.getState().clearTemporaryMappings();
    void clearConversionPreview([state.outputPath]);
    return { templateOverride, importRevision: state.importRevision + 1, ...idleInputReset(state.validationRevision) };
  }),

  selectProfile: (selectedProfileId) =>
    set((state) => {
      if (
        state.selectedProfileId === selectedProfileId ||
        state.jobStatus === 'running' ||
        state.isStartingJob
      ) {
        return state;
      }
      const hadActiveState =
        state.files.length > 0 ||
        state.validatedInputKey !== null ||
        state.activeInputKey !== null ||
        state.jobStatus !== 'idle';
      useViewportStore.getState().clearPreviewState();
      usePreflightStore.getState().clearTemporaryMappings();
      if (hadActiveState) {
        void clearConversionPreview([state.outputPath]);
      }
      return {
        selectedProfileId,
        importRevision: state.importRevision + 1,
        ...idleInputReset(state.validationRevision),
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
    set((state) => {
      if (
        (expectedRevision !== undefined && state.validationRevision !== expectedRevision) ||
        state.jobStatus === 'running' ||
        state.isStartingJob
      ) {
        return state;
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
        elapsedMs: state.startedAtMs ? Math.max(0, Date.now() - state.startedAtMs) : 0,
        startedAtMs: null,
      };
    }),

  failValidation: (message, expectedRevision) =>
    set((state) => {
      if (
        (expectedRevision !== undefined && state.validationRevision !== expectedRevision) ||
        state.jobStatus === 'running' ||
        state.isStartingJob
      ) {
        return state;
      }
      return {
        runMode: 'validation',
        jobStatus: 'failed',
        error: message,
        validatedInputKey: null,
        hostPreviewRevision: null,
        startedAtMs: null,
        elapsedMs: state.startedAtMs ? Math.max(0, Date.now() - state.startedAtMs) : 0,
      };
    }),

  cancelValidation: (expectedRevision) =>
    set((state) => {
      if (
        (expectedRevision !== undefined && state.validationRevision !== expectedRevision) ||
        state.jobStatus === 'running' ||
        state.isStartingJob
      ) {
        return state;
      }
      useViewportStore.getState().clearPreviewState();
      usePreflightStore.getState().clearTemporaryMappings();
      return {
        runMode: 'validation',
        validationRevision: state.validationRevision + 1,
        jobStatus: 'cancelled',
        validatedInputKey: null,
        hostPreviewRevision: null,
        error: null,
        startedAtMs: null,
        elapsedMs: state.startedAtMs ? Math.max(0, Date.now() - state.startedAtMs) : state.elapsedMs,
      };
    }),

  setHostPreviewRevision: (hostPreviewRevision, warnings, expectedValidationRevision, reviewedFingerprint) =>
    set((state) => {
      if (
        expectedValidationRevision !== undefined &&
        state.validationRevision !== expectedValidationRevision
      ) {
        return state;
      }
      return {
        hostPreviewRevision,
        warnings: warnings ? dedupeStrings(warnings) : state.warnings,
        ...(reviewedFingerprint !== undefined ? { reviewedFingerprint } : {}),
      };
    }),

  beginJobStart: () =>
    set({
      isStartingJob: true,
      error: null,
    }),

  startJob: (jobId, nowMs = Date.now(), inputKey) =>
    set((state) => ({
      runMode: 'build',
      activeInputKey: inputKey ?? state.activeInputKey,
      isStartingJob: false,
      jobId,
      jobStatus: 'running',
      percent: 0,
      stages: STAGE_ORDER.map((id, index) => ({
        id,
        state: index === 0 ? 'running' : 'pending',
      })),
      warnings: [],
      error: null,
      elapsedMs: 0,
      startedAtMs: nowMs,
      lastResult: null,
    })),

  applyPollSnapshot: (snapshot, nowMs = Date.now()) =>
    set((state) => {
      if (state.jobStatus !== 'running' || state.jobId !== snapshot.id) {
        return state;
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
        snapshot.status === 'completed'
          ? 100
          : (latestProgress?.percent ?? state.percent);

      const isTerminal = snapshot.status !== 'running';
      const buildError = summarizeErrors(snapshot.result?.build.errors ?? []);
      const requiresRevalidation = snapshot.error?.startsWith('REVALIDATION_REQUIRED:') === true;
      const validatedInputKey =
        requiresRevalidation ? null : snapshot.status === 'failed' && snapshot.error === 'NO_MAPPED_ELEMENTS'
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
    }),

  applyLocalBuildStatus: (snapshot, nowMs = Date.now()) =>
    set((state) => {
      if (state.jobStatus !== 'running' || state.jobId !== snapshot.jobId) return state;
      const status = localJobStatus(snapshot.status);
      const terminal = status === 'completed' || status === 'failed' || status === 'cancelled';
      const skipped = snapshot.totalSkipped > 0;
      const localWarnings = dedupeStrings([...state.warnings, ...snapshot.warnings]);
      const progressStage = status === 'completed' ? 'Complete' : snapshot.currentStage ?? '';
      const startedAtMs = terminal ? null : state.startedAtMs;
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
        startedAtMs,
      };
    }),

  markCancelled: () =>
    set((state) => ({
      isStartingJob: false,
      jobId: null,
      jobStatus: 'cancelled',
      startedAtMs: null,
      elapsedMs: state.startedAtMs ? Math.max(0, Date.now() - state.startedAtMs) : state.elapsedMs,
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
    set((state) =>
      state.startedAtMs === null
        ? state
        : { elapsedMs: Math.max(0, nowMs - state.startedAtMs) },
    ),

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
    set((state) => {
      useViewportStore.getState().clearPreviewState();
      usePreflightStore.getState().clearTemporaryMappings();
      usePreflightStore.getState().setDrawerOpen(false);
      return {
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
      };
    }),
}));
