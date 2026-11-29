import { buildGeometry, type GeometryRequest } from './geometryBuilder';

self.onmessage = (event: MessageEvent<GeometryRequest>) => {
  const response = buildGeometry(event.data);
  const batches = [...Object.values(response.cad), response.walls, response.columns];
  self.postMessage(response, { transfer: batches.flatMap(batch => [batch.positions.buffer, batch.indices.buffer]) });
};
