import { DEFAULT_FIRM_PROFILES } from '@/features/project-import/api/presets';
import type {
  ConversionJobSnapshot,
  ConversionStartRequest,
  FirmProfileOption,
  QueuedCadFile,
  ValidationOutcome,
} from '@/features/project-import/types';
import { waitForPendingPreviewClear } from '@/features/project-import/api/previewSessionIpc';
import { createQueuedCadFile } from '@/features/project-import/store/useProjectImportStore';
import { photinoBridge } from '@/shared/bridge/photinoBridge';
import type {
  CadCoordinationDecision,
  CadFileCoordinationOverride,
  InspectCadCoordinationRequest,
  OpenRevitDocumentResponse,
} from '@/shared/contracts/generated';

interface ConversionJobIdResponse {
  readonly id: string;
}

export function buildCoordinationOverrides(
  files: readonly QueuedCadFile[],
): readonly CadFileCoordinationOverride[] | undefined {
  const overrides: CadFileCoordinationOverride[] = [];
  for (const file of files) {
    const patch = file.coordinationOverride;
    const hasCustomRole = Boolean(file.cadRole && file.cadRole !== (file.role === 'xref' ? 'Xref' : undefined));
    if (!patch && !hasCustomRole) continue;
    overrides.push({
      path: file.path,
      role: patch?.role ?? file.cadRole ?? null,
      levelName: patch?.levelName ?? null,
      elevationMm: patch?.elevationMm ?? null,
      explicitMillimetersPerUnit: patch?.explicitMillimetersPerUnit ?? null,
      translationXMm: patch?.translationXMm ?? null,
      translationYMm: patch?.translationYMm ?? null,
      rotationDeg: patch?.rotationDeg ?? null,
      knownDistanceCheck: patch?.knownDistanceCheck ?? null,
      confirmContradictoryUnits: Boolean(patch?.confirmContradictoryUnits),
      regions: patch?.regions ?? null,
    });
  }
  return overrides.length > 0 ? overrides : undefined;
}

export function buildConversionRequest(
  files: readonly QueuedCadFile[],
  profiles: readonly FirmProfileOption[],
  selectedProfileId: string,
  outputPath: string,
  arabicCadNormalization = true,
  requireCoordinateAlignment = false,
): ConversionStartRequest | null {
  if (files.length === 0) {
    return null;
  }
  const profile = profiles.find((p) => p.id === selectedProfileId) ?? profiles[0];
  if (!profile) {
    return null;
  }
  const coordinationOverrides = buildCoordinationOverrides(files);
  return {
    cadPaths: files.map((file) => file.path),
    profilePath: profile.path,
    templatePath: profile.templatePath,
    outputPath,
    arabicCadNormalization,
    ...(coordinationOverrides ? { coordinationOverrides } : {}),
    ...(requireCoordinateAlignment ? { requireCoordinateAlignment } : {}),
  };
}

export function getConversionInputKey(request: ConversionStartRequest | null): string | null {
  if (!request) {
    return null;
  }
  return JSON.stringify({
    cadPaths: request.cadPaths,
    profilePath: request.profilePath,
    templatePath: request.templatePath,
    outputPath: request.outputPath,
    arabicCadNormalization: request.arabicCadNormalization ?? true,
    ...(request.coordinationOverrides ? { coordinationOverrides: request.coordinationOverrides } : {}),
    ...(request.requireCoordinateAlignment ? { requireCoordinateAlignment: true } : {}),
  });
}

function isMissingIpcMockOrHandler(error: unknown): boolean {
  if (!(error instanceof Error)) {
    return false;
  }
  return (
    error.message.includes('No browser mock registered for IPC method')
  );
}

export async function listFirmProfiles(): Promise<readonly FirmProfileOption[]> {
  try {
    return await photinoBridge.invoke<FirmProfileOption[]>('profiles.list');
  } catch (error) {
    if (isMissingIpcMockOrHandler(error)) {
      return DEFAULT_FIRM_PROFILES;
    }
    throw error;
  }
}

export async function browseCadFilesFromHost(): Promise<readonly QueuedCadFile[] | null> {
  try {
    const selected = await photinoBridge.invoke<
      Array<{
        name: string;
        path: string;
        sizeBytes: number;
        detail?: string;
        suggestedOutputPath?: string | null;
        autoRenamedFrom?: string | null;
        outputExists?: boolean;
      }>
    >('files.browseCad', undefined, 300_000);
    return selected
      .map((item) => createQueuedCadFile(item))
      .filter((item): item is QueuedCadFile => item !== null);
  } catch (error) {
    if (isMissingIpcMockOrHandler(error)) {
      return null;
    }
    throw error;
  }
}

export interface OutputPathResolution {
  readonly outputPath: string;
  readonly defaultOutputExists: boolean;
  readonly autoRenamedFrom: string | null;
}

export async function resolveOutputPathFromHost(
  cadPaths: readonly string[],
  saveAsNew = false,
): Promise<OutputPathResolution | null> {
  if (cadPaths.length === 0) {
    return null;
  }
  try {
    return await photinoBridge.invoke<OutputPathResolution>('files.resolveOutputPath', {
      cadPaths,
      saveAsNew,
    });
  } catch (error) {
    if (isMissingIpcMockOrHandler(error)) {
      return null;
    }
    throw error;
  }
}

export async function browseOutputPathFromHost(
  currentOutputPath?: string,
): Promise<{ path: string; exists: boolean } | null> {
  try {
    return await photinoBridge.invoke<{ path: string; exists: boolean } | null>(
      'files.browseOutput',
      { currentOutputPath },
      300_000,
    );
  } catch (error) {
    if (isMissingIpcMockOrHandler(error)) {
      return null;
    }
    throw error;
  }
}

export async function validateConversionInputs(
  request: ConversionStartRequest,
): Promise<ValidationOutcome> {
  await waitForPendingPreviewClear();
  try {
    return await photinoBridge.invoke<ValidationOutcome>('conversion.validate', request, 120_000);
  } catch (error) {
    if (isMissingIpcMockOrHandler(error)) {
      const hasPrimary = request.cadPaths.some((p) => !/xref/i.test(p));
      return {
        valid: request.cadPaths.length > 0 && hasPrimary,
        warnings: hasPrimary ? [] : ['Add a primary floor plan CAD file before building.'],
        errors: request.cadPaths.length === 0 ? ['At least one CAD file is required.'] : [],
      };
    }
    throw error;
  }
}

export async function startConversionJob(
  request: ConversionStartRequest,
): Promise<ConversionJobIdResponse> {
  await waitForPendingPreviewClear();
  try {
    return await photinoBridge.invoke<ConversionJobIdResponse>('conversion.start', request);
  } catch (error) {
    if (isMissingIpcMockOrHandler(error)) {
      return { id: `mock-job-${Date.now()}` };
    }
    throw error;
  }
}

export async function pollConversionJob(id: string): Promise<ConversionJobSnapshot> {
  try {
    return await photinoBridge.invoke<ConversionJobSnapshot>('conversion.poll', { id });
  } catch (error) {
    if (isMissingIpcMockOrHandler(error)) {
      return {
        id,
        status: 'completed',
        progress: [
          { stage: 'Ingestion', percent: 25 },
          { stage: 'Geometry', percent: 50 },
          { stage: 'Enrichment', percent: 75 },
          { stage: 'Complete', percent: 100 },
        ],
        result: {
          build: {
            succeeded: true,
            outputRvtPath: 'output/Reviteer_Model.rvt',
            passes: [],
            warnings: [],
            errors: [],
            elapsedMs: 120,
            outcome: 'Usable',
          },
          warnings: [],
        },
        error: null,
      };
    }
    throw error;
  }
}

export async function cancelConversionJob(id: string): Promise<boolean> {
  try {
    return await photinoBridge.invoke<boolean>('conversion.cancel', { id });
  } catch (error) {
    if (isMissingIpcMockOrHandler(error)) {
      return true;
    }
    throw error;
  }
}

function buildBrowserCoordinationFallback(
  request: InspectCadCoordinationRequest,
): CadCoordinationDecision {
  const overrideMap = new Map(
    (request.overrides ?? []).map((o) => [o.path.toLowerCase(), o]),
  );
  const files = request.cadPaths.map((path, index) => {
    const fileName = path.split(/[\\/]/).pop() ?? path;
    const ov = overrideMap.get(path.toLowerCase());
    const role = ov?.role ?? (/xref/i.test(fileName) ? 'Xref' : index === 0 ? 'PrimaryPlan' : 'FloorPlan');
    const scale = ov?.explicitMillimetersPerUnit ?? 1;
    return {
      fileId: `f${index}`,
      fileName,
      path,
      role,
      detectedInsUnits: 4,
      detectedUnitLabel: ov?.explicitMillimetersPerUnit ? 'override' : 'mm',
      unitStatus: ov?.knownDistanceCheck?.passed
        ? ('KnownDistanceVerified' as const)
        : ov?.explicitMillimetersPerUnit
          ? ('ExplicitOverride' as const)
          : ('Verified' as const),
      suggestedMillimetersPerUnit: null,
      effectiveMillimetersPerUnit: scale,
      unitEvidence: ov?.explicitMillimetersPerUnit ? `explicit scale (${scale} mm/unit)` : '$INSUNITS (mm)',
      sampleWidthsInDrawingUnits: [],
      extentMinDrawingUnits: null,
      extentMaxDrawingUnits: null,
      alignmentStatus: 'Resolved' as const,
      alignmentMethod: ov?.translationXMm || ov?.translationYMm || ov?.rotationDeg ? 'ExplicitTransform' : 'Identity',
      transform: {
        millimetersPerUnit: scale,
        sourceOriginMm: { x: 0, y: 0, z: 0 },
        targetOffsetMm: { x: ov?.translationXMm ?? 0, y: ov?.translationYMm ?? 0, z: ov?.elevationMm ?? 0 },
        rotationDeg: ov?.rotationDeg ?? 0,
        isRebased: false,
        sourceInsUnits: 4,
        unitEvidence: '$INSUNITS (mm)',
      },
      knownDistanceCheck: ov?.knownDistanceCheck ?? null,
      xrefCount: 0,
      resolvedXrefCount: 0,
      blockingReasons: [],
      levelName: ov?.levelName ?? null,
      elevationMm: ov?.elevationMm ?? 0,
    };
  });
  return {
    canBuild: true,
    requiresCoordinateAlignment: Boolean(request.requireCoordinateAlignment) || files.length > 1,
    sharedOriginMm: { x: 0, y: 0, z: 0 },
    trueNorthAngleDeg: -(overrideMap.get(request.cadPaths[0]?.toLowerCase() ?? '')?.rotationDeg ?? 0),
    alignmentStatus: 'Resolved',
    blockingReasons: [],
    files,
    xrefDiagnostics: [],
  };
}

export async function inspectCadCoordination(
  request: InspectCadCoordinationRequest,
): Promise<CadCoordinationDecision> {
  try {
    const result = await photinoBridge.invoke<CadCoordinationDecision>(
      'coordination.inspect',
      request,
      60_000,
    );
    if (!result || typeof result !== 'object' || !('canBuild' in result)) {
      return buildBrowserCoordinationFallback(request);
    }
    return result;
  } catch (error) {
    if (isMissingIpcMockOrHandler(error)) {
      return buildBrowserCoordinationFallback(request);
    }
    throw error;
  }
}

export async function openOutputInRevit(
  path: string,
): Promise<OpenRevitDocumentResponse> {
  try {
    const result = await photinoBridge.invoke<OpenRevitDocumentResponse | boolean>(
      'files.openInRevit',
      { path },
      30_000,
    );
    if (typeof result === 'boolean') {
      return { opened: result, is3DView: false };
    }
    return result;
  } catch (error) {
    if (isMissingIpcMockOrHandler(error)) {
      return { opened: true, is3DView: false };
    }
    throw error;
  }
}
