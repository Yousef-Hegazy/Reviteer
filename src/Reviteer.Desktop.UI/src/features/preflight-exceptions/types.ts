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

export type CadTextDisposition = 'ReferenceOnly' | 'ExportTextNote' | 'RoomLabel' | 'Ignore' | 'HeightAnnotation';

export interface PreflightTextItem {
  id: string;
  sourceEntityId: string;
  cadLayer: string;
  sourceKind: string;
  text: string;
  originalText: string;
  position: { x: number; y: number; z: number };
  rotationDeg: number;
  heightMm: number;
  horizontalAlignment: string;
  verticalAlignment: string;
  disposition: CadTextDisposition;
  roomRole?: string | null;
  blockName?: string | null;
  tagName?: string | null;
  fontName?: string | null;
  diagnosticCode?: string | null;
  diagnosticDetail?: string | null;
  reviewFlag?: string | null;
  reviewDetail?: string | null;
  matchedRoomId?: string | null;
  matchedRoomName?: string | null;
  matchedRoomNumber?: string | null;
  hasEntityOverride?: boolean;
  levelName: string;
}

export interface SetTextDispositionInput {
  elementId: string;
  cadLayer: string;
  applyToLayer: boolean;
  disposition: CadTextDisposition;
  roomRole?: string | null;
  levelName?: string | null;
}

export interface ResetTextDispositionInput {
  elementId: string;
  cadLayer: string;
  applyToLayer: boolean;
}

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
  exclusionKind?: 'none' | 'role' | 'manual';
  filePath?: string | null;
  role?: string | null;
  roleConfidence?: string | null;
  roleEvidence?: string | null;
  roleUncertaintyReason?: string | null;
  assignedLevelName?: string | null;
  assignedElevationMm?: number | null;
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
  roofs?: number;
  shafts?: number;
  stairs?: number;
  rooms: number;
  textNotes?: number;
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
  textReviewCount?: number;
  buildSummary?: BuildCategorySummary;
  excludedSummary?: ExcludedSummary;
  unknownLayers?: UnknownLayerSummary[];
  selectedRegionId?: string | null;
  items: PreflightExceptionItem[];
  textItems?: PreflightTextItem[];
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
