import { previewFixture } from '@/features/viewport-3d/api/previewFixture';
import type {
  PreflightDiagnosticsSnapshot,
  PreflightExceptionItem,
} from '@/features/preflight-exceptions/types';

export const BUILDING_SUGGESTION_CATEGORIES = new Set([
  'Walls',
  'Doors',
  'Windows',
  'Columns',
  'Stairs',
  'Grids',
]);

export const DEFAULT_FAMILY_BY_CATEGORY: Record<string, string> = {
  Walls: 'Basic Wall: Exterior 200mm',
  Doors: 'Single-Flush 900x2100',
  Windows: 'Fixed Window 1800x1400',
  Columns: 'Concrete-Rectangular-Column 400x400',
  Floors: 'Generic 200mm',
  Stairs: 'Assembled Stair',
  Grids: 'Grid',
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
    suggestedCategory: 'Columns',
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

export function buildFallbackPreflightSnapshot(): PreflightDiagnosticsSnapshot {
  const readyBase = Object.values(previewFixture.diagnostics ?? {}).filter((s) => s === 'green').length;
  return {
    readyCount: Math.max(readyBase, 6),
    amberCount: DEFAULT_PREFLIGHT_ITEMS.length,
    redCount: 0,
    items: DEFAULT_PREFLIGHT_ITEMS.map((item) => ({ ...item })),
  };
}
