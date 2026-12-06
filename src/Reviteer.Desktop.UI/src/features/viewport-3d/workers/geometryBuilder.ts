import type {
  BuildingLevel,
  ViewportCadBlock,
  ViewportCadEntity,
  ViewportColumnElement,
  ViewportFloorSlab,
  ViewportOpeningElement,
  ViewportRoofElement,
  ViewportRoomElement,
  ViewportShaftOpeningElement,
  ViewportTextLabel,
  ViewportWallElement,
} from '@/shared/contracts/generated';

/** Coordinates are millimetres: CAD X/Y maps to Three X/Z, elevation to Y. */
export interface GeometryRequest {
  id: string;
  entities: readonly ViewportCadEntity[];
  blocks?: readonly ViewportCadBlock[];
  textLabels?: readonly ViewportTextLabel[];
  walls: readonly ViewportWallElement[];
  openings: readonly ViewportOpeningElement[];
  levels: readonly BuildingLevel[];
  rooms?: readonly ViewportRoomElement[];
  columns?: readonly ViewportColumnElement[];
  slabs?: readonly ViewportFloorSlab[];
  roofs?: readonly ViewportRoofElement[];
  shaftOpenings?: readonly ViewportShaftOpeningElement[];
}

export interface GeometryBatch {
  positions: Float32Array;
  indices: Uint32Array;
  ranges: GeometryRange[];
}

export interface GeometryRange { id: string; start: number; count: number }

export interface GeometryResponse {
  id: string;
  /** Independent line-segment batches preserve CAD layer toggles. */
  cad: Record<string, GeometryBatch>;
  /** 3D wall mesh batches grouped by source CAD layer. */
  walls: Record<string, GeometryBatch>;
  /** 3D column mesh batches grouped by source CAD layer. */
  columns: Record<string, GeometryBatch>;
  /** Projected 2D text labels (TEXT/MTEXT/ATTRIB). */
  textLabels?: readonly ViewportTextLabel[];
  bounds: { minX: number; maxX: number; minZ: number; maxZ: number };
}

/**
 * Growable typed-array batch: amortised doubling avoids boxed `number[]` growth and the
 * full array-to-typed-array copy of the old builder. `vc`/`ic` are the used lengths.
 */
interface MutableBatch { positions: Float32Array; indices: Uint32Array; vc: number; ic: number; ranges: GeometryRange[] }
const batch = (): MutableBatch => ({ positions: new Float32Array(256), indices: new Uint32Array(128), vc: 0, ic: 0, ranges: [] });
const freeze = (b: MutableBatch): GeometryBatch => ({ positions: b.positions.slice(0, b.vc), indices: b.indices.slice(0, b.ic), ranges: b.ranges });

function reserve(b: MutableBatch, floats: number, ints: number) {
  if (b.vc + floats > b.positions.length) {
    const next = new Float32Array(Math.max(b.positions.length * 2, b.vc + floats));
    next.set(b.positions.subarray(0, b.vc));
    b.positions = next;
  }
  if (b.ic + ints > b.indices.length) {
    const next = new Uint32Array(Math.max(b.indices.length * 2, b.ic + ints));
    next.set(b.indices.subarray(0, b.ic));
    b.indices = next;
  }
}

function line(b: MutableBatch, ax: number, ay: number, az: number, cx: number, cy: number, cz: number) {
  reserve(b, 6, 2);
  const i = b.vc / 3;
  const p = b.positions;
  p[b.vc++] = ax; p[b.vc++] = ay; p[b.vc++] = az;
  p[b.vc++] = cx; p[b.vc++] = cy; p[b.vc++] = cz;
  b.indices[b.ic++] = i; b.indices[b.ic++] = i + 1;
}

interface Affine2D { a: number; b: number; c: number; d: number; tx: number; ty: number }
const IDENTITY_2D: Affine2D = { a: 1, b: 0, c: 0, d: 1, tx: 0, ty: 0 };

function compose2D(outer: Affine2D, inner: Affine2D): Affine2D {
  return {
    a: outer.a * inner.a + outer.b * inner.c,
    b: outer.a * inner.b + outer.b * inner.d,
    c: outer.c * inner.a + outer.d * inner.c,
    d: outer.c * inner.b + outer.d * inner.d,
    tx: outer.a * inner.tx + outer.b * inner.ty + outer.tx,
    ty: outer.c * inner.tx + outer.d * inner.ty + outer.ty,
  };
}

function insertTransform(entity: ViewportCadEntity, basePoint: { x: number; y: number } | null | undefined): Affine2D {
  const p = entity.points[0];
  const sx = entity.scale?.x && Number.isFinite(entity.scale.x) ? entity.scale.x : 1;
  const sy = entity.scale?.y && Number.isFinite(entity.scale.y) ? entity.scale.y : 1;
  const rad = ((entity.rotationDeg ?? 0) * Math.PI) / 180;
  const a = Math.cos(rad) * sx, b = -Math.sin(rad) * sy;
  const c = Math.sin(rad) * sx, d = Math.cos(rad) * sy;
  const ox = basePoint?.x ?? 0, oy = basePoint?.y ?? 0;
  return { a, b, c, d, tx: p.x - a * ox - b * oy, ty: p.y - c * ox - d * oy };
}

function cadEntity(b: MutableBatch, entity: ViewportCadEntity, blocks: ReadonlyMap<string, ViewportCadBlock>, xf: Affine2D = IDENTITY_2D, active: Set<string> = new Set()) {
  const type = entity.type.toUpperCase();
  if (type === 'INSERT') {
    if (!entity.blockName || !entity.points.length) return;
    const key = entity.blockName.toLowerCase();
    const block = blocks.get(key);
    if (!block || active.has(key)) return;
    active.add(key);
    const childXf = compose2D(xf, insertTransform(entity, block.basePoint));
    for (const child of block.entities) cadEntity(b, child, blocks, childXf, active);
    active.delete(key);
    return;
  }
  const points = entity.points;
  const arc = (cx: number, cy: number, radius: number, start: number, sweep: number, z0: number, z1: number) => {
    const count = Math.max(1, Math.ceil(Math.abs(sweep) / (Math.PI / 18)));
    const prevLx = cx + radius * Math.cos(start);
    const prevLy = cy + radius * Math.sin(start);
    let prevX = xf.a * prevLx + xf.b * prevLy + xf.tx;
    let prevY = z0;
    let prevZ = xf.c * prevLx + xf.d * prevLy + xf.ty;
    for (let i = 1; i <= count; i++) {
      const t = i / count;
      const lx = cx + radius * Math.cos(start + sweep * t);
      const ly = cy + radius * Math.sin(start + sweep * t);
      const nx = xf.a * lx + xf.b * ly + xf.tx;
      const ny = z0 + (z1 - z0) * t;
      const nz = xf.c * lx + xf.d * ly + xf.ty;
      line(b, prevX, prevY, prevZ, nx, ny, nz);
      prevX = nx; prevY = ny; prevZ = nz;
    }
  };
  if ((type === 'CIRCLE' || type === 'ARC') && points.length && entity.radiusMm && entity.radiusMm > 0) {
    const start = (entity.startAngleDeg ?? 0) * Math.PI / 180;
    const end = (entity.endAngleDeg ?? 0) * Math.PI / 180;
    const sweep = type === 'CIRCLE' ? 2 * Math.PI : ((end - start) % (2 * Math.PI) + 2 * Math.PI) % (2 * Math.PI);
    if (sweep > 0) arc(points[0].x, points[0].y, entity.radiusMm, start, sweep, points[0].z, points[0].z);
    return;
  }
  const segment = (i: number, j: number) => {
    const a = points[i], c = points[j], bulge = entity.vertexBulges?.[i] ?? 0;
    const dx = c.x - a.x, dy = c.y - a.y, chord = Math.hypot(dx, dy);
    if (!bulge || !chord) {
      line(
        b,
        xf.a * a.x + xf.b * a.y + xf.tx, a.z, xf.c * a.x + xf.d * a.y + xf.ty,
        xf.a * c.x + xf.b * c.y + xf.tx, c.z, xf.c * c.x + xf.d * c.y + xf.ty,
      );
      return;
    }
    const offset = chord * (1 - bulge * bulge) / (4 * bulge);
    const cx = (a.x + c.x) / 2 - dy / chord * offset;
    const cy = (a.y + c.y) / 2 + dx / chord * offset;
    arc(cx, cy, Math.hypot(a.x - cx, a.y - cy), Math.atan2(a.y - cy, a.x - cx), 4 * Math.atan(bulge), a.z, c.z);
  };
  for (let i = 1; i < points.length; i++) segment(i - 1, i);
  if (entity.isClosed && points.length > 2) segment(points.length - 1, 0);
}

type Cut = { left: number; right: number; bottom: number; top: number };
function wallGeometry(b: MutableBatch, wall: ViewportWallElement, openings: readonly ViewportOpeningElement[], elevation: number) {
  const dx = wall.end.x - wall.start.x, dz = wall.end.y - wall.start.y;
  const length = Math.hypot(dx, dz), height = wall.heightMm, half = wall.thicknessMm / 2;
  if (!(length > 0 && height > 0 && half > 0)) return;
  const ux = dx / length, uz = dz / length;
  const cuts: Cut[] = openings.filter(o => o.wallId === wall.id && o.widthMm > 0 && o.heightMm > 0).map(o => {
    const center = (o.position.x - wall.start.x) * ux + (o.position.y - wall.start.y) * uz;
    return { left: Math.max(0, center - o.widthMm / 2), right: Math.min(length, center + o.widthMm / 2), bottom: Math.max(0, o.sillHeightMm), top: Math.min(height, o.sillHeightMm + o.heightMm) };
  }).filter(c => c.left < c.right && c.bottom < c.top);
  const xs = [...new Set([0, length, ...cuts.flatMap(c => [c.left, c.right])])].sort((a, c) => a - c);
  const ys = [...new Set([0, height, ...cuts.flatMap(c => [c.bottom, c.top])])].sort((a, c) => a - c);
  const solid = (i: number, j: number) => i >= 0 && j >= 0 && i < xs.length - 1 && j < ys.length - 1 && !cuts.some(c => (xs[i] + xs[i + 1]) / 2 > c.left && (xs[i] + xs[i + 1]) / 2 < c.right && (ys[j] + ys[j + 1]) / 2 > c.bottom && (ys[j] + ys[j + 1]) / 2 < c.top);
  const vertex = (x: number, y: number, side: number) => [wall.start.x + ux * x - uz * side, elevation + y, wall.start.y + uz * x + ux * side];
  const quad = (a: number[], c: number[], d: number[], e: number[]) => {
    reserve(b, 12, 6);
    const i = b.vc / 3;
    for (const v of [a, c, d, e]) { b.positions[b.vc++] = v[0]; b.positions[b.vc++] = v[1]; b.positions[b.vc++] = v[2]; }
    const ix = b.indices;
    ix[b.ic++] = i; ix[b.ic++] = i + 2; ix[b.ic++] = i + 1; ix[b.ic++] = i; ix[b.ic++] = i + 3; ix[b.ic++] = i + 2;
  };
  for (let i = 0; i < xs.length - 1; i++) for (let j = 0; j < ys.length - 1; j++) {
    if (!solid(i, j)) continue;
    const [x0, x1, y0, y1] = [xs[i], xs[i + 1], ys[j], ys[j + 1]];
    const v = (x: number, y: number, s: number) => vertex(x, y, s);
    quad(v(x0,y0,half),v(x0,y1,half),v(x1,y1,half),v(x1,y0,half));
    quad(v(x1,y0,-half),v(x1,y1,-half),v(x0,y1,-half),v(x0,y0,-half));
    if (!solid(i - 1,j)) quad(v(x0,y0,-half),v(x0,y1,-half),v(x0,y1,half),v(x0,y0,half));
    if (!solid(i + 1,j)) quad(v(x1,y0,half),v(x1,y1,half),v(x1,y1,-half),v(x1,y0,-half));
    if (!solid(i,j - 1)) quad(v(x0,y0,half),v(x1,y0,half),v(x1,y0,-half),v(x0,y0,-half));
    if (!solid(i,j + 1)) quad(v(x0,y1,-half),v(x1,y1,-half),v(x1,y1,half),v(x0,y1,half));
  }
}

export function buildGeometry(request: GeometryRequest): GeometryResponse {
  const blocks = new Map<string, ViewportCadBlock>((request.blocks ?? []).map(blk => [blk.name.toLowerCase(), blk]));
  const layers = new Map<string, MutableBatch>();
  for (const entity of request.entities) {
    const layerName = entity.xrefPath ? `${entity.layer}::xref` : entity.layer;
    let layer = layers.get(layerName);
    if (!layer) { layer = batch(); layers.set(layerName, layer); }
    const start = layer.ic;
    cadEntity(layer, entity, blocks);
    layer.ranges.push({ id: entity.id, start, count: layer.ic - start });
  }
  const elevations = new Map(request.levels.map(level => [level.id, level.elevationMm]));
  const addOutline = (layerName: string, id: string, pts: readonly {x: number; y: number}[], yElev = 10) => {
    let target = layers.get(layerName);
    if (!target) { target = batch(); layers.set(layerName, target); }
    const start = target.ic;
    for (let i = 0; i < pts.length; i++) {
      const a = pts[i], b = pts[(i + 1) % pts.length];
      line(target, a.x, yElev, a.y, b.x, yElev, b.y);
    }
    target.ranges.push({id, start, count: target.ic - start});
  };
  for (const slab of request.slabs ?? []) {
    const y = (slab.levelId ? (elevations.get(slab.levelId) ?? 0) : 0) + (slab.heightOffsetMm ?? 0) + 10;
    addOutline('A-SLAB', slab.id, slab.boundary, y);
    for (const inner of slab.innerBoundaries ?? []) addOutline('A-SLAB', `${slab.id}-hole`, inner, y);
  }
  for (const roof of request.roofs ?? []) {
    const y = (elevations.get(roof.levelId) ?? 0) + (roof.heightOffsetMm ?? 0) + 10;
    addOutline('A-ROOF', roof.id, roof.boundary, y);
    for (const inner of roof.innerBoundaries ?? []) addOutline('A-ROOF', `${roof.id}-hole`, inner, y);
  }
  for (const shaft of request.shaftOpenings ?? []) {
    const y0 = elevations.get(shaft.levelId) ?? 0;
    addOutline('A-SHFT', shaft.id, shaft.boundary, y0 + 10);
    addOutline('A-SHFT', `${shaft.id}-top`, shaft.boundary, y0 + shaft.heightMm);
  }
  for (const room of request.rooms ?? []) addOutline('A-ROOM', room.id, room.boundary);
  for (const column of request.columns ?? []) {
    const {x, y} = column.position, w = column.widthMm / 2, d = column.depthMm / 2;
    addOutline(column.sourceLayer || 'S-COLUMN', column.id, [{x:x-w,y:y-d},{x:x+w,y:y-d},{x:x+w,y:y+d},{x:x-w,y:y+d}]);
  }
  const wallById = new Map(request.walls.map(w => [w.id, w]));
  for (const opening of request.openings) {
    const wall = wallById.get(opening.wallId);
    if (!wall) continue;
    const dx = wall.end.x - wall.start.x, dy = wall.end.y - wall.start.y, length = Math.hypot(dx, dy);
    if (!length) continue;
    const x = dx / length * opening.widthMm / 2, y = dy / length * opening.widthMm / 2;
    addOutline('A-OPENING', opening.id, [{x: opening.position.x-x, y: opening.position.y-y}, {x: opening.position.x+x, y: opening.position.y+y}]);
  }
  const getOrCreate = (map: Map<string, MutableBatch>, key: string) => {
    let target = map.get(key);
    if (!target) { target = batch(); map.set(key, target); }
    return target;
  };
  const openingsByWall = new Map<string, ViewportOpeningElement[]>();
  for (const opening of request.openings) {
    let list = openingsByWall.get(opening.wallId);
    if (!list) { list = []; openingsByWall.set(opening.wallId, list); }
    list.push(opening);
  }
  const walls = new Map<string, MutableBatch>();
  for (const wall of request.walls) {
    const target = getOrCreate(walls, wall.sourceLayer || 'A-WALL');
    const start = target.ic;
    wallGeometry(target, wall, openingsByWall.get(wall.id) ?? [], elevations.get(wall.levelId) ?? 0);
    target.ranges.push({ id: wall.id, start, count: target.ic - start });
  }
  const columns = new Map<string, MutableBatch>();
  for (const column of request.columns ?? []) {
    const target = getOrCreate(columns, column.sourceLayer || 'S-COLUMN');
    const start = target.ic;
    const angle = column.rotationDeg * Math.PI / 180, dx = Math.cos(angle) * column.widthMm / 2, dy = Math.sin(angle) * column.widthMm / 2;
    wallGeometry(target, {id: column.id, levelId: column.levelId, start: {x: column.position.x-dx, y: column.position.y-dy}, end: {x: column.position.x+dx, y: column.position.y+dy}, thicknessMm: column.depthMm, heightMm: column.heightMm}, [], elevations.get(column.levelId) ?? 0);
    target.ranges.push({id: column.id, start, count: target.ic - start});
  }
  let minX = Infinity, maxX = -Infinity, minZ = Infinity, maxZ = -Infinity;
  for (const map of [layers, walls, columns]) {
    for (const b of map.values()) {
      for (let i = 0; i < b.vc; i += 3) {
        if (b.positions[i] < minX) minX = b.positions[i];
        if (b.positions[i] > maxX) maxX = b.positions[i];
        if (b.positions[i + 2] < minZ) minZ = b.positions[i + 2];
        if (b.positions[i + 2] > maxZ) maxZ = b.positions[i + 2];
      }
    }
  }
  const textLabels: ViewportTextLabel[] = [...(request.textLabels ?? [])];
  if (textLabels.length === 0) {
    for (const entity of request.entities) {
      const kind = entity.type.toUpperCase();
      if ((kind === 'TEXT' || kind === 'MTEXT' || kind === 'ATTRIB') && entity.text && entity.points.length > 0) {
        textLabels.push({
          id: entity.id,
          sourceEntityId: entity.id,
          layer: entity.layer,
          sourceKind: kind,
          text: entity.text,
          position: entity.points[0],
          rotationDeg: entity.rotationDeg ?? 0,
          heightMm: entity.textHeightMm ?? 250,
          horizontalAlignment: entity.horizontalAlignment ?? 'Left',
          verticalAlignment: entity.verticalAlignment ?? 'Baseline',
          disposition: 'ReferenceOnly',
          xrefPath: entity.xrefPath ?? null,
        });
      }
    }
  }
  for (const label of textLabels) {
    if (label.position.x < minX) minX = label.position.x;
    if (label.position.x > maxX) maxX = label.position.x;
    if (label.position.y < minZ) minZ = label.position.y;
    if (label.position.y > maxZ) maxZ = label.position.y;
  }
  const freezeRecord = (map: Map<string, MutableBatch>) => Object.fromEntries([...map].map(([name, data]) => [name, freeze(data)]));
  const bounds = Number.isFinite(minX) ? {minX, maxX, minZ, maxZ} : {minX: -5000, maxX: 5000, minZ: -5000, maxZ: 5000};
  return { id: request.id, cad: freezeRecord(layers), walls: freezeRecord(walls), columns: freezeRecord(columns), textLabels, bounds };
}

