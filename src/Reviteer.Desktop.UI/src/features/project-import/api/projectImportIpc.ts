import { buildBrowserCoordinationFallback } from '@/features/project-import/api/coordinationFallback';
import {
  buildConversionRequest,
  buildCoordinationOverrides,
  getConversionInputKey,
} from '@/features/project-import/api/conversionRequest';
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
  InspectCadCoordinationRequest,
  OpenRevitDocumentResponse,
} from '@/shared/contracts/generated';

export { buildConversionRequest, buildCoordinationOverrides, getConversionInputKey };

interface ConversionJobIdResponse {
  readonly id: string;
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
