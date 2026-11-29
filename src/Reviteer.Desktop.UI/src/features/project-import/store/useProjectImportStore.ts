import { create } from 'zustand';
import { DEFAULT_FIRM_PROFILES } from '@/features/project-import/api/presets';
import type {
  CadFileKind,
  ConversionJobSnapshot,
  ConversionResultPayload,
  PipelineStageId,
  PipelineStageItem,
  QueuedCadFile,
  SidebarTab,
  ValidationOutcome,
} from '@/features/project-import/types';

export type JobStatus = 'idle' | 'validating' | 'running' | 'completed' | 'cancelled' | 'failed';

export const STAGE_ORDER: readonly PipelineStageId[] = [
  'Ingestion',
  'Geometry',
  'Enrichment',
  'RevitBridge',
];

function createInitialStages(): PipelineStageItem[] {
  return STAGE_ORDER.map((id) => ({ id, state: 'pending' }));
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

export function createQueuedCadFile(
  file: Pick<QueuedCadFile, 'name' | 'path' | 'sizeBytes'> & Partial<Pick<QueuedCadFile, 'detail'>>,
): QueuedCadFile | null {
  const kind = parseCadKind(file.name);
  if (!kind) {
    return null;
  }
  const isXref = /xref/i.test(file.name);
  return {
    id: `${file.path.toLowerCase()}::${file.sizeBytes}`,
    name: file.name,
    path: file.path,
    sizeBytes: file.sizeBytes,
    kind,
    role: isXref ? 'xref' : 'primary',
    detail: file.detail,
    status: isXref ? 'xref' : 'ready',
  };
}

export interface ProjectImportState {
  activeTab: SidebarTab;
  isCollapsed: boolean;
  isRulesSheetOpen: boolean;
  files: QueuedCadFile[];
  selectedProfileId: string;
  outputPath: string;
  jobId: string | null;
  jobStatus: JobStatus;
  percent: number;
  stages: PipelineStageItem[];
  warnings: string[];
  error: string | null;
  elapsedMs: number;
  startedAtMs: number | null;
  lastResult: ConversionResultPayload | null;
  setActiveTab: (tab: SidebarTab) => void;
  toggleCollapsed: () => void;
  setRulesSheetOpen: (open: boolean) => void;
  addFiles: (incoming: readonly QueuedCadFile[]) => void;
  removeFile: (id: string) => void;
  selectProfile: (profileId: string) => void;
  startValidation: () => void;
  finishValidation: (outcome: ValidationOutcome) => void;
  failValidation: (message: string) => void;
  startJob: (jobId: string, nowMs?: number) => void;
  applyPollSnapshot: (snapshot: ConversionJobSnapshot, nowMs?: number) => void;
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
): PipelineStageItem[] {
  const next = current.map((s) => ({ ...s }));
  const stageIndex = STAGE_ORDER.indexOf(progressStage as PipelineStageId);

  if (progressStage === 'Complete' || finalStatus === 'completed') {
    return next.map((stage) => ({
      ...stage,
      state: stage.id === 'Enrichment' && hasWarnings ? 'warning' : 'completed',
    }));
  }

  if (stageIndex >= 0) {
    for (let i = 0; i < next.length; i += 1) {
      if (i < stageIndex) {
        next[i].state = next[i].id === 'Enrichment' && hasWarnings ? 'warning' : 'completed';
      } else if (i === stageIndex) {
        next[i].state = finalStatus === 'failed' ? 'failed' : 'running';
      }
    }
  } else if (finalStatus === 'failed') {
    const runningIdx = next.findIndex((s) => s.state === 'running');
    const targetIdx = runningIdx >= 0 ? runningIdx : 0;
    next[targetIdx].state = 'failed';
  }

  return next;
}

export const useProjectImportStore = create<ProjectImportState>()((set) => ({
  activeTab: 'import',
  isCollapsed: false,
  isRulesSheetOpen: false,
  files: [],
  selectedProfileId: DEFAULT_FIRM_PROFILES[0]?.id ?? '',
  outputPath: 'output/Reviteer_Model.rvt',
  jobId: null,
  jobStatus: 'idle',
  percent: 0,
  stages: createInitialStages(),
  warnings: [],
  error: null,
  elapsedMs: 0,
  startedAtMs: null,
  lastResult: null,

  setActiveTab: (activeTab) => set({ activeTab }),
  toggleCollapsed: () => set((state) => ({ isCollapsed: !state.isCollapsed })),
  setRulesSheetOpen: (isRulesSheetOpen) => set({ isRulesSheetOpen }),

  addFiles: (incoming) =>
    set((state) => {
      const byPath = new Map(state.files.map((file) => [file.path.toLowerCase(), file]));
      for (const item of incoming) {
        byPath.set(item.path.toLowerCase(), item);
      }
      const files = Array.from(byPath.values());
      return { files, outputPath: deriveOutputPath(files) };
    }),

  removeFile: (id) =>
    set((state) => {
      const files = state.files.filter((file) => file.id !== id);
      return { files, outputPath: deriveOutputPath(files) };
    }),

  selectProfile: (selectedProfileId) => set({ selectedProfileId }),

  startValidation: () =>
    set({
      jobId: null,
      jobStatus: 'validating',
      percent: 0,
      stages: createInitialStages(),
      warnings: [],
      error: null,
      elapsedMs: 0,
      startedAtMs: Date.now(),
      lastResult: null,
    }),

  finishValidation: (outcome) =>
    set((state) => ({
      jobStatus: outcome.valid ? 'completed' : 'failed',
      percent: outcome.valid ? 100 : state.percent,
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
      error: outcome.errors[0] ?? null,
      elapsedMs: state.startedAtMs ? Math.max(0, Date.now() - state.startedAtMs) : 0,
      startedAtMs: null,
    })),

  failValidation: (message) =>
    set((state) => ({
      jobStatus: 'failed',
      error: message,
      startedAtMs: null,
      elapsedMs: state.startedAtMs ? Math.max(0, Date.now() - state.startedAtMs) : 0,
    })),

  startJob: (jobId, nowMs = Date.now()) =>
    set({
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
    }),

  applyPollSnapshot: (snapshot, nowMs = Date.now()) =>
    set((state) => {
      const latestProgress = snapshot.progress[snapshot.progress.length - 1];
      const combinedWarnings = dedupeStrings([
        ...state.warnings,
        ...(snapshot.result?.warnings ?? []),
        ...(snapshot.result?.build.warnings ?? []),
      ]);

      let nextStages = state.stages;
      for (const evt of snapshot.progress) {
        nextStages = advanceStages(nextStages, evt.stage, combinedWarnings.length > 0, snapshot.status);
      }
      if (snapshot.progress.length === 0 && snapshot.status !== 'running') {
        nextStages = advanceStages(nextStages, '', combinedWarnings.length > 0, snapshot.status);
      }

      const nextPercent =
        snapshot.status === 'completed'
          ? 100
          : (latestProgress?.percent ?? state.percent);

      const isTerminal = snapshot.status !== 'running';
      const buildError = summarizeErrors(snapshot.result?.build.errors ?? []);

      return {
        jobId: isTerminal ? null : state.jobId,
        jobStatus: snapshot.status,
        percent: nextPercent,
        stages: nextStages,
        warnings: combinedWarnings,
        error: snapshot.error ?? buildError ?? state.error,
        lastResult: snapshot.result ?? state.lastResult,
        elapsedMs: state.startedAtMs ? Math.max(0, nowMs - state.startedAtMs) : state.elapsedMs,
        startedAtMs: isTerminal ? null : state.startedAtMs,
      };
    }),

  markCancelled: () =>
    set((state) => ({
      jobId: null,
      jobStatus: 'cancelled',
      startedAtMs: null,
      elapsedMs: state.startedAtMs ? Math.max(0, Date.now() - state.startedAtMs) : state.elapsedMs,
    })),

  failJobStart: (message) =>
    set({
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
    set({
      jobId: null,
      jobStatus: 'idle',
      percent: 0,
      stages: createInitialStages(),
      warnings: [],
      error: null,
      elapsedMs: 0,
      startedAtMs: null,
      lastResult: null,
    }),
}));
