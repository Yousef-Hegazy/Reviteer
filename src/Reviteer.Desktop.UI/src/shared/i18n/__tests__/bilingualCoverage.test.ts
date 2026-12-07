import { describe, expect, it } from 'vitest';
import ar from '@/shared/i18n/locales/ar.json';
import en from '@/shared/i18n/locales/en.json';

// Raw source of every UI file, bundled by Vite at test time (no Node fs access needed).
const sources = import.meta.glob('/src/**/*.{ts,tsx}', {
  query: '?raw',
  import: 'default',
  eager: true,
}) as Record<string, string>;

const LOCALE_DIR = '/src/shared/i18n/locales/';

function lookup(dict: unknown, dotted: string): unknown {
  return dotted
    .split('.')
    .reduce<unknown>((node, part) => (node && typeof node === 'object' ? (node as Record<string, unknown>)[part] : undefined), dict);
}

function leafKeys(dict: Record<string, unknown>, prefix = ''): string[] {
  return Object.entries(dict).flatMap(([name, value]) => {
    const dotted = prefix ? `${prefix}.${name}` : name;
    return value && typeof value === 'object' ? leafKeys(value as Record<string, unknown>, dotted) : [dotted];
  });
}

// Screens whose visible copy was audited for English-only or hardcoded text (WP29).
const AUDITED_SCREENS = [
  'src/features/guided-conversion/components/AdvancedClarifications.tsx',
  'src/features/project-import/components/BuildProgressSection.tsx',
  'src/features/project-import/components/CadFileCoordinationSheet.tsx',
  'src/features/project-import/components/CoordinationDecisionCard.tsx',
  'src/features/qa-reports/components/QaReportView.tsx',
  'src/features/account/components/AccountSheet.tsx',
];

describe('bilingual copy on audited screens', () => {
  for (const file of AUDITED_SCREENS) {
    it(`${file} resolves every literal translation key in en and ar`, () => {
      const source = sources[`/${file}`];
      expect(source, file).toBeDefined();
      // Complete literal keys only: t('a.b', ...) or t('a.b'); concatenated prefixes are covered by the hygiene test.
      const keys = [...source.matchAll(/\bt\(\s*'([\w.]+)'\s*[,)]/g)].map((match) => match[1]);
      for (const key of keys) {
        expect(lookup(en, key), `en: ${key}`).toBeTypeOf('string');
        expect(lookup(ar, key), `ar: ${key}`).toBeTypeOf('string');
      }
    });
  }

  it('keeps no English-only ternaries for Arabic copy', () => {
    for (const file of AUDITED_SCREENS) {
      expect(sources[`/${file}`], file).not.toMatch(/isArabic\s*\?/);
    }
  });
});

describe('locale dictionary hygiene', () => {
  it('has no en.json key left without a usage in src', () => {
    const usage = Object.entries(sources)
      .filter(([file]) => !file.startsWith(LOCALE_DIR) && !file.includes('__tests__'))
      .map(([, source]) => source)
      .join('\n');
    // Dynamic lookups such as t(`prefix.${value}`) or t('prefix.' + value) cover every key under the prefix.
    const prefixes = new Set<string>();
    for (const match of usage.matchAll(/[`'"]([A-Za-z_]\w*\.[\w.]*)\$\{/g)) prefixes.add(match[1]);
    for (const match of usage.matchAll(/['"]([A-Za-z_][\w.]*\.)['"]\s*\+/g)) prefixes.add(match[1]);

    const unused = leafKeys(en as Record<string, unknown>).filter((key) => {
      const literal = [`'${key}'`, `"${key}"`, `\`${key}\``].some((token) => usage.includes(token));
      return !literal && ![...prefixes].some((prefix) => key.startsWith(prefix));
    });
    expect(unused).toEqual([]);
  });
});
