import type { RevitAvailabilityStatus } from '@/features/health-shell/api/useRevitStatus';
import type { CadFileRole, ConversionWarning } from '@/shared/contracts/generated';
import type {
  CadFileKind,
  ConversionJobSnapshot,
  ConversionOutcomeKind,
  PipelineStageId,
  PipelineStageItem,
  QueuedCadFile,
} from '@/features/project-import/types';

export const STAGE_ORDER: readonly PipelineStageId[] = [
  'Ingestion',
  'Geometry',
  'Enrichment',
  'RevitBridge',
];

export function createInitialStages(): PipelineStageItem[] {
  return STAGE_ORDER.map((id) => ({ id, state: 'pending' }));
}

export function idleInputReset(validationRevision: number) {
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

export function mergeWarningItems(
  current: Record<string, ConversionWarning>,
  items: readonly ConversionWarning[] | null | undefined,
): Record<string, ConversionWarning> {
  if (!items || items.length === 0) return current;
  const next = { ...current };
  for (const item of items) next[item.message.trim()] = item;
  return next;
}

export function dedupeStrings(items: readonly string[]): string[] {
  return Array.from(new Set(items.map((item) => item.trim()).filter(Boolean)));
}

export function summarizeErrors(items: readonly string[]): string | null {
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

export function localJobStatus(status: string): ConversionJobSnapshot['status'] {
  const value = status.toLowerCase();
  if (value.includes('cancel')) return 'cancelled';
  if (value.includes('fail') || value.includes('error')) return 'failed';
  if (value.includes('complete') || value.includes('success') || value === 'partial') return 'completed';
  if (value.includes('running') || value.includes('progress') || value === 'queued' || value === 'accepted') return 'running';
  return 'unknown';
}

export function localOutcomeKind(outcome: string): ConversionOutcomeKind {
  const value = outcome.toLowerCase();
  if (value.includes('partial')) return 'partial';
  if (value.includes('cancel')) return 'cancelled';
  if (value.includes('fail') || value.includes('error')) return 'confirmed_failure';
  if (value.includes('success') || value.includes('succeed') || value === 'completed') return 'succeeded';
  if (value.includes('running') || value.includes('progress') || value === 'queued' || value === 'accepted') return 'running';
  return 'unknown';
}

export function deriveOutputPath(files: readonly QueuedCadFile[]): string {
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

export function advanceStages(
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
