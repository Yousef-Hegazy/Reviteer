import { describe, expect, it } from 'vitest';
import ar from '@/shared/i18n/locales/ar.json';
import en from '@/shared/i18n/locales/en.json';

function flattenKeys(obj: Record<string, unknown>, prefix = ''): string[] {
  const keys: string[] = [];
  for (const [key, value] of Object.entries(obj)) {
    const path = prefix ? `${prefix}.${key}` : key;
    if (value !== null && typeof value === 'object' && !Array.isArray(value)) {
      keys.push(...flattenKeys(value as Record<string, unknown>, path));
    } else {
      keys.push(path);
      expect(String(value).trim().length, `Empty translation for ${path}`).toBeGreaterThan(0);
    }
  }
  return keys.sort();
}

describe('Bilingual i18n dictionary parity', () => {
  it('has identical key paths and non-empty values in en.json and ar.json', () => {
    const enKeys = flattenKeys(en as Record<string, unknown>);
    const arKeys = flattenKeys(ar as Record<string, unknown>);
    expect(arKeys).toEqual(enKeys);
  });
});
