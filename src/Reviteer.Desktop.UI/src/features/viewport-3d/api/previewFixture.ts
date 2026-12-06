import type { RawCadGraph, SemanticBuildingModel, ViewportPreviewResponse } from '@/shared/contracts/generated';

export interface ViewportPreview extends Omit<ViewportPreviewResponse, 'revision' | 'rawCadGraph' | 'semanticModel'> {
  readonly revision?: number;
  readonly rawCadGraph: RawCadGraph | ViewportPreviewResponse['rawCadGraph'];
  readonly semanticModel: SemanticBuildingModel | ViewportPreviewResponse['semanticModel'];
  readonly diagnostics?: Record<string, 'green' | 'amber' | 'red'>;
  readonly rawJsonChunks?: readonly string[];
  readonly layers?: readonly string[];
  readonly levelName?: string | null;
}

export interface FixtureViewportPreview {
  rawCadGraph: RawCadGraph;
  semanticModel: SemanticBuildingModel;
  diagnostics: Record<string, 'green' | 'amber' | 'red'>;
  revision?: number;
}

const levelId = 'ground';
const points = (pairs: number[][]) => pairs.map(([x, y]) => ({ x, y }));
const perimeter = points([[0, 0], [14000, 0], [14000, 10000], [0, 10000]]);
const walls: SemanticBuildingModel['walls'] = [
  { id: 'w1', levelId, start: perimeter[0], end: perimeter[1], thicknessMm: 200, heightMm: 3200, heightSource: 'ProfileDefault', role: 'Exterior', sourceLayer: 'A-WALL' },
  { id: 'w2', levelId, start: perimeter[1], end: perimeter[2], thicknessMm: 200, heightMm: 3200, heightSource: 'ProfileDefault', role: 'Exterior', sourceLayer: 'A-WALL' },
  { id: 'w3', levelId, start: perimeter[2], end: perimeter[3], thicknessMm: 200, heightMm: 3200, heightSource: 'ProfileDefault', role: 'Exterior', sourceLayer: 'A-WALL' },
  { id: 'w4', levelId, start: perimeter[3], end: perimeter[0], thicknessMm: 200, heightMm: 3200, heightSource: 'ProfileDefault', role: 'Exterior', sourceLayer: 'A-WALL' },
  { id: 'w5', levelId, start: {x: 5000, y: 0}, end: {x: 5000, y: 7000}, thicknessMm: 150, heightMm: 3200, heightSource: 'ProfileDefault', role: 'Interior', sourceLayer: 'A-WALL' },
  { id: 'w6', levelId, start: {x: 5000, y: 7000}, end: {x: 14000, y: 7000}, thicknessMm: 150, heightMm: 3200, heightSource: 'ProfileDefault', role: 'Interior', sourceLayer: 'A-WALL' },
];
const entities: RawCadGraph['entities'] = [
  ...walls.map(w => ({ id: `cad-${w.id}`, layer: 'A-WALL', type: 'LINE', points: [{...w.start, z: 0}, {...w.end, z: 0}] })),
  { id: 'grid-a', layer: 'S-GRID', type: 'LINE', points: [{x: 5000, y: -500, z: 0}, {x: 5000, y: 10500, z: 0}] },
  { id: 'xref-a', layer: 'XREF', type: 'LINE', xrefPath: 'site.dwg', points: [{x: -1000, y: -1000, z: 0}, {x: 15000, y: -1000, z: 0}] },
];
export const previewFixture: FixtureViewportPreview = {
  rawCadGraph: { sourceFileName: 'ksa-villa.dwg', units: 'mm', origin: {x: 0, y: 0, z: 0}, layers: ['A-WALL', 'S-GRID', 'XREF'].map(name => ({name, colorIndex: 7, isVisible: true})), entities, blocks: [], diagnostics: [] },
  semanticModel: {
    projectInfo: {name: 'KSA Villa', trueNorthAngleDeg: 0}, levels: [{id: levelId, name: 'Level 01 Ground', elevationMm: 0}],
    grids: [{id: 'g1', name: 'A', start: {x: 5000, y: 0}, end: {x: 5000, y: 10000}}], walls,
    openings: [
      {id: 'door-1', wallId: 'w1', kind: 'Door', position: {x: 7000, y: 0}, widthMm: 1200, heightMm: 2400, sillHeightMm: 0, heightSource: 'ProfileDefault', usage: 'MainEntrance'},
      {id: 'window-1', wallId: 'w3', kind: 'Window', position: {x: 10000, y: 10000}, widthMm: 1800, heightMm: 1400, sillHeightMm: 900, heightSource: 'ProfileDefault', usage: 'Standard'},
    ],
    floorSlabs: [{id: 'slab-1', levelId, boundary: perimeter, thicknessMm: 200, heightOffsetMm: -200, isWetArea: false, innerBoundaries: []}],
    rooms: [{id: 'room-1', levelId, name: 'Majlis', boundary: points([[0, 0], [5000, 0], [5000, 7000], [0, 7000]])}, {id: 'room-2', levelId, name: 'Family living', boundary: points([[5000, 0], [14000, 0], [14000, 7000], [5000, 7000]])}],
    columns: [{id: 'column-1', levelId, position: {x: 5000, y: 7000}, shape: 'Rectangular', widthMm: 400, depthMm: 400, heightMm: 3200, rotationDeg: 0, heightSource: 'ProfileDefault', sourceLayer: 'S-COLUMN'}],
    beams: [], stairs: [], ramps: [], ceilings: [], roofs: [], shaftOpenings: [], textNotes: [],
  }, diagnostics: {w1: 'green', w5: 'amber', 'door-1': 'green', 'column-1': 'amber'},
};
