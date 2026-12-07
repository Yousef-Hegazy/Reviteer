import type { ConversionWarning } from '@/shared/contracts/generated';

export type WarningItemLookup = Readonly<Record<string, ConversionWarning>>;

export interface WarningEntry {
  readonly message: string;
  readonly subject: string | null | undefined;
}

export interface WarningGroup {
  readonly code: string;
  readonly warnings: readonly WarningEntry[];
}

/** Display priority when two groups have the same size; unknown codes sort last. */
const CODE_PRIORITY = [
  'unmapped_layer',
  'unhosted_opening',
  'dropped_entity',
  'ambiguous_host',
  'curved_skipped',
  'defaulted',
  'other',
];

const priorityOf = (code: string) => {
  const index = CODE_PRIORITY.indexOf(code);
  return index === -1 ? CODE_PRIORITY.length : index;
};

/** Groups warnings by the host-supplied code (never by parsing message text). Warnings the host did not classify fall into `other`. */
export function groupWarnings(warnings: readonly string[], items: WarningItemLookup): WarningGroup[] {
  const byCode = new Map<string, WarningEntry[]>();
  for (const message of warnings) {
    const item = items[message.trim()];
    const code = item?.code ?? 'other';
    const list = byCode.get(code) ?? [];
    list.push({ message, subject: item?.subject });
    byCode.set(code, list);
  }
  return Array.from(byCode, ([code, list]) => ({ code, warnings: list })).sort(
    (a, b) => b.warnings.length - a.warnings.length || priorityOf(a.code) - priorityOf(b.code),
  );
}

export function countWarningsByCode(warnings: readonly string[], items: WarningItemLookup, code: string): number {
  return warnings.filter((message) => (items[message.trim()]?.code ?? 'other') === code).length;
}
