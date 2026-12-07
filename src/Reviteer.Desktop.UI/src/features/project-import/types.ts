import type { RevitAvailabilityStatus } from '@/features/health-shell/api/useRevitStatus';
import type {
  BuildRevitModelResponse,
  ComplianceAdvisory,
  CadCoordinationDecision,
  CadFileCoordinationOverride,
  CadFileRole,
  ConversionWarning,
  FirmProfile,
} from '@/shared/contracts/generated';

export type SidebarTab = 'import' | 'layers' | 'audit';
export type CadFileKind = 'dwg' | 'dxf';
export type CadFileStatus = 'ready' | 'xref' | 'error';

export type CadFileCoordinationPatch = Omit<CadFileCoordinationOverride, 'path' | 'confirmContradictoryUnits'> & {
  readonly confirmContradictoryUnits?: boolean;
};

export interface QueuedCadFile {
  readonly id: string;
  readonly name: string;
  readonly path: string;
  readonly sizeBytes: number;
  readonly kind: CadFileKind;
  readonly role: 'primary' | 'xref';
  readonly cadRole?: CadFileRole;
  readonly coordinationOverride?: CadFileCoordinationPatch;
  readonly detail?: string;
  readonly status: CadFileStatus;
  readonly suggestedOutputPath?: string | null;
  readonly autoRenamedFrom?: string | null;
  readonly outputExists?: boolean;
}

export interface FirmProfileOption {
  readonly id: string;
  readonly path: string;
  readonly profile: FirmProfile;
  readonly units: 'mm' | 'cm' | 'm';
  readonly templateName: string;
  readonly templatePath: string | null;
  readonly revitTarget: string;
}

export type PipelineStageId = 'Ingestion' | 'Geometry' | 'Enrichment' | 'RevitBridge';
export type PipelineStageState = 'pending' | 'running' | 'completed' | 'warning' | 'failed';

export interface PipelineStageItem {
  readonly id: PipelineStageId;
  readonly state: PipelineStageState;
  readonly detail?: string;
}

export interface ConversionStartRequest {
  readonly cadPaths: readonly string[];
  readonly profilePath: string;
  readonly templatePath: string | null;
  readonly outputPath: string;
  readonly overwriteExisting?: boolean;
  readonly arabicCadNormalization?: boolean;
  readonly coordinationOverrides?: readonly CadFileCoordinationOverride[];
  readonly requireCoordinateAlignment?: boolean;
  readonly reviewedFingerprint?: string;
}

export interface ConversionProgressEvent {
  readonly stage: string;
  readonly percent: number;
}

export interface QaSourceEvidence {
  readonly id: string;
  readonly fileName: string;
  readonly layer: string;
  readonly region?: string | null;
  readonly status: string;
  readonly warning?: string | null;
  readonly location?: { readonly x: number; readonly y: number } | null;
}

export interface ConversionResultPayload {
  readonly build: BuildRevitModelResponse;
  readonly advisories?: readonly ComplianceAdvisory[];
  readonly sources?: readonly QaSourceEvidence[];
  readonly warnings: readonly string[];
  readonly warningItems?: readonly ConversionWarning[];
}

export type ConversionOutcomeKind =
  | 'running'
  | 'succeeded'
  | 'partial'
  | 'cancelled'
  | 'confirmed_failure'
  | 'unknown';

export interface ConversionJobSnapshot {
  readonly id: string;
  readonly status: 'running' | 'completed' | 'cancelled' | 'failed' | 'unknown';
  readonly progress: readonly ConversionProgressEvent[];
  readonly result: ConversionResultPayload | null;
  readonly error: string | null;
  readonly outcomeKind?: ConversionOutcomeKind | null;
  readonly outputFileExistsOnDisk?: boolean | null;
  readonly revitAvailability?: RevitAvailabilityStatus | null;
}

export interface ValidationOutcome {
  readonly valid: boolean;
  readonly warnings: readonly string[];
  readonly warningItems?: readonly ConversionWarning[];
  readonly errors: readonly string[];
  readonly revision?: number;
  readonly fingerprint?: string;
  readonly coordination?: CadCoordinationDecision | null;
}
