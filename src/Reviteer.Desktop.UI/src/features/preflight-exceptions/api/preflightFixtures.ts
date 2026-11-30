import { previewFixture } from '@/features/viewport-3d/api/previewFixture';
import type {
  BuildCategorySummary,
  PreflightDiagnosticsSnapshot,
  PreflightExceptionItem,
  UnknownLayerSummary,
} from '@/features/preflight-exceptions/types';

export const SUPPORTED_REVIT_CATEGORIES = [
  'Walls',
  'Doors',
  'Windows',
  'Columns',
  'Floors',
  'Rooms',
] as const;

export const BUILDING_SUGGESTION_CATEGORIES = new Set<string>(SUPPORTED_REVIT_CATEGORIES);

export const DEFAULT_FAMILY_BY_CATEGORY: Record<string, string> = {
  Walls: 'Basic Wall: Exterior 200mm',
  Doors: 'Single-Flush 900x2100',
  Windows: 'Fixed Window 1800x1400',
  Columns: 'Concrete-Rectangular-Column 400x400',
  Floors: 'Generic 200mm',
  Rooms: 'Room',
  Ignore: 'Ignore',
};

export const DEFAULT_PREFLIGHT_ITEMS: PreflightExceptionItem[] = [
  {
    id: 'ex-w5',
    elementId: 'w5',
    cadLayer: 'A-WALL-TEMP',
    severity: 'amber',
    reasonCode: 'UNMAPPED_LAYER',
    suggestedCategory: 'Walls',
    suggestedFamily: 'Basic Wall: Interior 150mm',
    levelName: 'Level 01 Ground',
    defaultHeightMm: 3200,
    defaultSillMm: 0,
    detectedThicknessMm: 150,
  },
  {
    id: 'ex-col1',
    elementId: 'column-1',
    cadLayer: 'S-COLS-MISC',
    severity: 'amber',
    reasonCode: 'AMBIGUOUS_MAPPING',
    suggestedCategory: 'Review',
    suggestedFamily: 'Concrete-Rectangular-Column 400x400',
    levelName: 'Level 01 Ground',
    defaultHeightMm: 3200,
    defaultSillMm: 0,
  },
  {
    id: 'ex-w6',
    elementId: 'w6',
    cadLayer: 'A-WALL-TEMP',
    severity: 'amber',
    reasonCode: 'UNMAPPED_LAYER',
    suggestedCategory: 'Walls',
    suggestedFamily: 'Basic Wall: Interior 150mm',
    levelName: 'Level 01 Ground',
    defaultHeightMm: 3200,
    defaultSillMm: 0,
    detectedThicknessMm: 150,
  },
  {
    id: 'ex-win1',
    elementId: 'window-1',
    cadLayer: 'A-GLAZ-CW',
    severity: 'amber',
    reasonCode: 'FALLBACK_FAMILY',
    suggestedCategory: 'Windows',
    suggestedFamily: 'Fixed Window 1800x1400',
    levelName: 'Level 01 Ground',
    defaultHeightMm: 1400,
    defaultSillMm: 900,
  },
  {
    id: 'ex-w4',
    elementId: 'w4',
    cadLayer: 'A-PARAPET',
    severity: 'amber',
    reasonCode: 'DEVIATION',
    suggestedCategory: 'Walls',
    suggestedFamily: 'Najdi Parapet 235mm',
    levelName: 'Level 01 Ground',
    defaultHeightMm: 1200,
    defaultSillMm: 0,
    detectedThicknessMm: 235,
  },
];

export function buildSemanticSummaryFromModel(
  model = previewFixture.semanticModel,
): BuildCategorySummary {
  const walls = model.walls.length;
  const doors = model.openings.filter((o) => o.kind === 'Door').length;
  const windows = model.openings.filter((o) => o.kind === 'Window').length;
  const columns = model.columns.length;
  const floors = model.floorSlabs.length;
  const rooms = model.rooms.length;
  const buildableGeometryCount = walls + doors + windows + columns + floors;
  const totalElements = buildableGeometryCount + rooms;
  const counts: Record<string, number> = {
    Walls: walls,
    Doors: doors,
    Windows: windows,
    Columns: columns,
    Floors: floors,
    Rooms: rooms,
  };
  return {
    levels: model.levels.length,
    walls,
    doors,
    windows,
    columns,
    floors,
    rooms,
    totalElements,
    buildableGeometryCount,
    missingCategories: SUPPORTED_REVIT_CATEGORIES.filter((c) => (counts[c] ?? 0) === 0),
  };
}

export function deriveUnknownLayers(items: readonly PreflightExceptionItem[]): UnknownLayerSummary[] {
  const grouped = new Map<string, { cadLayer: string; ids: Set<string>; suggestedCategory: string }>();
  for (const item of items) {
    if (item.severity === 'green' || item.suggestedCategory === 'Ignore') continue;
    const isUnknown =
      !BUILDING_SUGGESTION_CATEGORIES.has(item.suggestedCategory) ||
      item.reasonCode === 'AMBIGUOUS_MAPPING';
    if (!isUnknown) continue;
    const key = item.cadLayer.toLowerCase();
    const existing = grouped.get(key);
    if (existing) {
      existing.ids.add(item.elementId);
    } else {
      grouped.set(key, {
        cadLayer: item.cadLayer,
        ids: new Set([item.elementId]),
        suggestedCategory: item.suggestedCategory || 'Review',
      });
    }
  }
  return Array.from(grouped.values())
    .map((entry) => ({
      cadLayer: entry.cadLayer,
      elementCount: entry.ids.size,
      suggestedCategory: entry.suggestedCategory,
    }))
    .sort((a, b) => b.elementCount - a.elementCount || a.cadLayer.localeCompare(b.cadLayer));
}

export function buildFallbackPreflightSnapshot(): PreflightDiagnosticsSnapshot {
  const items = DEFAULT_PREFLIGHT_ITEMS.map((item) => ({ ...item }));
  const buildSummary = buildSemanticSummaryFromModel(previewFixture.semanticModel);
  return {
    readyCount: buildSummary.totalElements,
    amberCount: items.length,
    redCount: 0,
    buildSummary,
    excludedSummary: { elementCount: 0, layers: [], regionCount: 0 },
    unknownLayers: deriveUnknownLayers(items),
    selectedRegionId: null,
    items,
  };
}
