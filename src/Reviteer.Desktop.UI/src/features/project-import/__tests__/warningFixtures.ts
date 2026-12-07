import type { ConversionWarning } from '@/shared/contracts/generated';

const PREFIXES: ReadonlyArray<readonly [string, string]> = [
  ['Unmapped layer:', 'unmapped_layer'],
  ['Unhosted opening:', 'unhosted_opening'],
];

/** Test stand-in for the host's ConversionWarningClassifier (the UI itself never parses message text). */
export function classifyWarnings(messages: readonly string[]): ConversionWarning[] {
  return messages.map((message) => {
    const hit = PREFIXES.find(([prefix]) => message.startsWith(prefix));
    if (hit) return { code: hit[1], message, subject: message.slice(hit[0].length).trim().split(' ')[0] };
    return { code: /\b(default(?:ed)?|assumption)\b/i.test(message) ? 'defaulted' : 'other', message };
  });
}
