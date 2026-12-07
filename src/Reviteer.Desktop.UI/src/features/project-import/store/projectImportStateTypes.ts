import type { RevitAvailabilityStatus } from '@/features/health-shell/api/useRevitStatus';
import type { CadCoordinationDecision, CadFileRole, ConversionWarning, LocalBuildStatusResult } from '@/shared/contracts/generated';
import type {
  CadFileCoordinationPatch,
  ConversionJobSnapshot,
  ConversionOutcomeKind,
  ConversionResultPayload,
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
