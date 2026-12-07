import type { CadTextDisposition, PreflightTextItem } from '@/features/preflight-exceptions/types';

export type TextFilter = 'all' | 'review' | 'ExportTextNote' | 'RoomLabel' | 'Ignore';

export const DISPOSITIONS: readonly CadTextDisposition[] = [
  'ReferenceOnly',
  'ExportTextNote',
  'RoomLabel',
  'HeightAnnotation',
  'Ignore',
];

export const ROW_PAGE_SIZE = 25;

export function isShxOnlyWarning(item: PreflightTextItem): boolean {
  if (item.disposition === 'Ignore') return false;
  const code = item.reviewFlag ?? item.diagnosticCode;
  return code === 'UNSUPPORTED_FONT' && (!item.reviewFlag || item.reviewFlag === 'UNSUPPORTED_FONT');
}

export function needsTextDecision(item: PreflightTextItem): boolean {
  if (item.disposition === 'Ignore') return false;
  const code = item.reviewFlag ?? item.diagnosticCode;
  if (!code) return false;
  return !isShxOnlyWarning(item);
}

export function getDominantDisposition(items: readonly PreflightTextItem[]): CadTextDisposition {
  const counts = new Map<CadTextDisposition, number>();
  for (const item of items) {
    counts.set(item.disposition, (counts.get(item.disposition) ?? 0) + 1);
  }
  let best: CadTextDisposition = items[0]?.disposition ?? 'ReferenceOnly';
  let bestCount = -1;
  for (const [disp, count] of counts.entries()) {
    if (count > bestCount) {
      best = disp;
      bestCount = count;
    }
  }
  return best;
}
