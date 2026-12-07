import { describe, expect, it } from 'vitest';

// Every UI source file, bundled by Vite at test time.
const sources = import.meta.glob('/src/**/*.{ts,tsx}', {
  query: '?raw',
  import: 'default',
  eager: true,
}) as Record<string, string>;

const MINIMUM_TEXT_PX = 12;

describe('minimum readable text size (NFR-09 bilingual readability)', () => {
  it('uses no arbitrary text-size token below 12px in production UI code', () => {
    const offenders = Object.entries(sources)
      .filter(([file]) => !file.includes('__tests__'))
      .flatMap(([file, source]) =>
        [...source.matchAll(/text-\[(\d+(?:\.\d+)?)px\]/g)]
          .filter((match) => Number(match[1]) < MINIMUM_TEXT_PX)
          .map((match) => `${file}: ${match[0]}`),
      );
    expect(offenders).toEqual([]);
  });
});
