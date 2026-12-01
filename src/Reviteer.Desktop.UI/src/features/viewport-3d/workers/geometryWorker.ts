import { buildGeometry, type GeometryRequest, type GeometryResponse } from './geometryBuilder';

export type GeometryWorkerError = { id: string; error: string };
export type GeometryWorkerMessage = GeometryResponse | GeometryWorkerError;

self.onmessage = (event: MessageEvent<GeometryRequest>) => {
  try {
    const response = buildGeometry(event.data);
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
