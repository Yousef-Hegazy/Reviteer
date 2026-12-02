import type { ViewportPreviewResponse } from '@/shared/contracts/generated';
import { buildGeometry, type GeometryRequest, type GeometryResponse } from './geometryBuilder';

export type GeometryWorkerChunkRequest = {
  id: string;
  rawJsonChunks: readonly string[];
};

export type GeometryWorkerInput = GeometryRequest | GeometryWorkerChunkRequest;
export type GeometryWorkerError = { id: string; error: string };
export type GeometryWorkerMessage = GeometryResponse | GeometryWorkerError;

function toGeometryRequest(input: GeometryWorkerInput): GeometryRequest {
  if ('rawJsonChunks' in input && Array.isArray(input.rawJsonChunks)) {
    const parsed = JSON.parse(input.rawJsonChunks.join('')) as ViewportPreviewResponse;
    return {
      id: input.id,
      entities: parsed.rawCadGraph.entities,
      blocks: parsed.rawCadGraph.blocks,
      textLabels: parsed.rawCadGraph.textLabels ?? [],
      walls: parsed.semanticModel.walls,
      openings: parsed.semanticModel.openings,
      levels: parsed.semanticModel.levels,
      rooms: parsed.semanticModel.rooms,
      columns: parsed.semanticModel.columns,
      slabs: parsed.semanticModel.floorSlabs,
      roofs: parsed.semanticModel.roofs,
      shaftOpenings: parsed.semanticModel.shaftOpenings,
    };
  }
  return input as GeometryRequest;
}

self.onmessage = (event: MessageEvent<GeometryWorkerInput>) => {
  try {
    const response = buildGeometry(toGeometryRequest(event.data));
    const batches = [
      ...Object.values(response.cad),
      ...Object.values(response.walls),
      ...Object.values(response.columns),
    ];
    self.postMessage(response, { transfer: batches.flatMap(batch => [batch.positions.buffer, batch.indices.buffer]) });
  } catch (error) {
    self.postMessage({
      id: event.data?.id ?? 'unknown',
      error: error instanceof Error && error.message ? error.message : 'Geometry worker failed.',
    } satisfies GeometryWorkerError);
  }
};
