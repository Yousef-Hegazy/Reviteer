export interface GridWorkerRequest {
  size: number;
  divisions: number;
}

export interface GridWorkerResponse {
  positions: Float32Array;
}

self.onmessage = (event: MessageEvent<GridWorkerRequest>) => {
  const { size, divisions } = event.data;
  const step = size / divisions;
  const half = size / 2;
  const lineCount = (divisions + 1) * 2;
  const positions = new Float32Array(lineCount * 2 * 3);

  let offset = 0;
  for (let i = 0; i <= divisions; i++) {
    const coord = -half + i * step;

    // Line parallel to Z
    positions[offset++] = coord;
    positions[offset++] = 0;
    positions[offset++] = -half;
    positions[offset++] = coord;
    positions[offset++] = 0;
    positions[offset++] = half;

    // Line parallel to X
    positions[offset++] = -half;
    positions[offset++] = 0;
    positions[offset++] = coord;
    positions[offset++] = half;
    positions[offset++] = 0;
    positions[offset++] = coord;
  }

  const response: GridWorkerResponse = { positions };
  self.postMessage(response, { transfer: [positions.buffer] });
};
