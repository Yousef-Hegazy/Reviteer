export type PreflightSeverity = 'green' | 'amber' | 'red';

export type PreflightReasonCode =
  | 'READY'
  | 'UNMAPPED_LAYER'
  | 'FALLBACK_FAMILY'
  | 'AMBIGUOUS_MAPPING'
  | 'DEVIATION';

export type ExceptionFilter =
  | 'all'
  | 'UNMAPPED_LAYER'
  | 'FALLBACK_FAMILY'
  | 'AMBIGUOUS_MAPPING'
  | 'DEVIATION';

export type TierTab = 'tier1' | 'tier2' | 'tier3';

export interface PreflightExceptionItem {
  id: string;
  elementId: string;
  cadLayer: string;
  severity: PreflightSeverity;
  reasonCode: PreflightReasonCode;
  suggestedCategory: string;
  suggestedFamily: string;
  levelName: string;
  defaultHeightMm: number;
  defaultSillMm: number;
  detectedThicknessMm?: number;
  resolved?: boolean;
}

export interface CadBoundsMm {
  minX: number;
  maxX: number;
  minY: number;
  maxY: number;
}

export interface PreflightRegionSummary {
  id: string;
  boundsMm: CadBoundsMm;
  elementCount: number;
  activeCount?: number;
  excludedCount?: number;
  status?: 'active' | 'partial' | 'excluded';
  elementIds: string[];
  layers: string[];
  sampleText?: string | null;
}

export interface BuildCategorySummary {
  levels: number;
  walls: number;
  doors: number;
  windows: number;
  columns: number;
  floors: number;
  rooms: number;
  totalElements: number;
  buildableGeometryCount: number;
  missingCategories: string[];
}

export interface ExcludedSummary {
  elementCount: number;
  layers: string[];
  regionCount: number;
}

export interface UnknownLayerSummary {
  cadLayer: string;
  elementCount: number;
  suggestedCategory: string;
}

export interface PreflightDiagnosticsSnapshot {
  readyCount: number;
  amberCount: number;
  redCount: number;
  buildSummary?: BuildCategorySummary;
  excludedSummary?: ExcludedSummary;
  unknownLayers?: UnknownLayerSummary[];
  selectedRegionId?: string | null;
  items: PreflightExceptionItem[];
  regions?: PreflightRegionSummary[];
}

export interface Tier1OverrideInput {
  elementId: string;
  cadLayer: string;
  applyToLayer: boolean;
  category: string;
  family: string;
  levelName: string;
  heightMm: number;
  sillMm: number;
}

export interface Tier2Settings {
  templatePath: string;
  generateFloorPlans: boolean;
  generateElevations: boolean;
  generateSchedules: boolean;
  generateAnnotations: boolean;
  gapHealingToleranceMm: number;
  wallPairingMaxThicknessMm: number;
  angleSnapToleranceDeg: number;
}

export interface Tier3WallTypeDuplication {
  sourceWallType: string;
  newWallTypeName: string;
  thicknessMm: number;
  profileName: string;
}
