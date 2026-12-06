import { describe, expect, it } from 'vitest';
// The lockfile sits at the UI package root, one level above src.
import lock from '@/../pnpm-lock.yaml?raw';

// Regression guard for audit TOOL-01 (cross-spawn advisories) and TOOL-02
// (i18next deepExtend advisory). Every resolved copy in the lockfile must be
// at or above the first patched release.

function resolvedVersions(name: string): string[] {
  const pattern = new RegExp(`^ {2}${name}@(\\d+\\.\\d+\\.\\d+)`, 'gm');
  return [...lock.matchAll(pattern)].map((match) => match[1]);
}

function atLeast(version: string, minimum: string): boolean {
  const a = version.split('.').map(Number);
  const b = minimum.split('.').map(Number);
  for (let i = 0; i < 3; i += 1) {
    if (a[i] !== b[i]) return a[i] > b[i];
  }
  return true;
}

describe('patched dependency versions in the UI lockfile', () => {
  it('resolves every cross-spawn copy to 7.1.1 or newer', () => {
    const versions = resolvedVersions('cross-spawn');
    expect(versions.length).toBeGreaterThan(0);
    for (const version of versions) {
      expect(atLeast(version, '7.1.1')).toBe(true);
    }
  });

  it('resolves i18next to 26.3.4 or newer', () => {
    const versions = resolvedVersions('i18next');
    expect(versions.length).toBeGreaterThan(0);
    for (const version of versions) {
      expect(atLeast(version, '26.3.4')).toBe(true);
    }
  });
});
