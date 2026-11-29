import { DEFAULT_FIRM_PROFILES } from '@/features/project-import/api/presets';
import type {
  ConversionJobSnapshot,
  ConversionStartRequest,
  FirmProfileOption,
  QueuedCadFile,
  ValidationOutcome,
} from '@/features/project-import/types';
import { createQueuedCadFile } from '@/features/project-import/store/useProjectImportStore';
import { photinoBridge } from '@/shared/bridge/photinoBridge';

interface ConversionJobIdResponse {
  readonly id: string;
}

function isMissingIpcMockOrHandler(error: unknown): boolean {
  if (!(error instanceof Error)) {
    return false;
  }
  return (
    error.message.includes('No browser mock registered for IPC method') ||
    error.message.includes('Unknown IPC method')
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
      Array<{ name: string; path: string; sizeBytes: number; detail?: string }>
    >('files.browseCad');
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

export async function validateConversionInputs(
  request: ConversionStartRequest,
): Promise<ValidationOutcome> {
  try {
    return await photinoBridge.invoke<ValidationOutcome>('conversion.validate', request);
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
