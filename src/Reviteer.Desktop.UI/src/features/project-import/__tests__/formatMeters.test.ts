import { describe, expect, it } from 'vitest';
import { formatMeters } from '@/features/project-import/formatMeters';

describe('formatMeters', () => {
  it('formats millimetres as two-decimal metres in English', () => {
    expect(formatMeters(3000, 'en')).toBe('3.00 m');
    expect(formatMeters(-250, 'en')).toBe('-0.25 m');
  });

  it('localizes the unit for Arabic instead of hardcoding the Latin letter', () => {
    const arabic = formatMeters(3000, 'ar');
    expect(arabic).not.toBe(formatMeters(3000, 'en'));
    expect(arabic).toContain('م');
    expect(arabic).not.toMatch(/\bm\b/);
  });
});
