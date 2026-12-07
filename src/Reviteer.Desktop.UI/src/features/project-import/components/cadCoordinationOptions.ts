import type { CadFileRole, CadRegionRole } from '@/shared/contracts/generated';

export const CAD_ROLES: readonly CadFileRole[] = [
  'PrimaryPlan',
  'Building',
  'FloorPlan',
  'Xref',
  'SiteSurvey',
  'Elevation',
  'Section',
  'Detail',
  'Reference',
];

export const REGION_ROLES: readonly CadRegionRole[] = [
  'Building',
  'Storey',
  'SectionElevation',
  'Detail',
  'Reference',
];

export const SCALE_PRESETS: ReadonlyArray<{ value: string; labelKey: string; scale?: number }> = [
  { value: 'auto', labelKey: 'projectImport.coordination.scaleAuto' },
  { value: '1', labelKey: 'projectImport.coordination.scaleMm', scale: 1 },
  { value: '10', labelKey: 'projectImport.coordination.scaleCm', scale: 10 },
  { value: '1000', labelKey: 'projectImport.coordination.scaleM', scale: 1000 },
  { value: '25.4', labelKey: 'projectImport.coordination.scaleIn', scale: 25.4 },
  { value: '304.8', labelKey: 'projectImport.coordination.scaleFt', scale: 304.8 },
  { value: 'custom', labelKey: 'projectImport.coordination.scaleCustom' },
];

export function resolveScalePresetValue(scale: number | null | undefined): string {
  if (!scale || !Number.isFinite(scale)) return 'auto';
  const match = SCALE_PRESETS.find((p) => p.scale !== undefined && Math.abs(p.scale - scale) < 1e-6);
  return match ? match.value : 'custom';
}

export function parseOptionalNumber(raw: string): number | null {
  const trimmed = raw.trim();
  if (!trimmed) return null;
  const parsed = Number(trimmed);
  return Number.isFinite(parsed) ? parsed : null;
}
