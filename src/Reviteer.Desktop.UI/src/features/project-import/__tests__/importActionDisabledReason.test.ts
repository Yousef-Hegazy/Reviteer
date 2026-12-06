import { describe, expect, it } from 'vitest';
import {
  getImportActionDisabledReason,
  type ImportActionGateState,
} from '@/features/project-import/components/importActionDisabledReason';

const enabled: ImportActionGateState = {
  hasFiles: true,
  hasProfile: true,
  isBusy: false,
  isMutationPending: false,
  isScopeBlocked: false,
  isCoordinationBlocked: false,
};

describe('getImportActionDisabledReason (FE-11)', () => {
  it('returns null when both actions are enabled', () => {
    expect(getImportActionDisabledReason(enabled)).toBeNull();
  });

  it('explains a missing drawing first', () => {
    expect(getImportActionDisabledReason({ ...enabled, hasFiles: false, hasProfile: false })).toBe('noDrawing');
  });

  it('explains a missing profile', () => {
    expect(getImportActionDisabledReason({ ...enabled, hasProfile: false })).toBe('noProfile');
  });

  it('explains busy jobs and pending mutations', () => {
    expect(getImportActionDisabledReason({ ...enabled, isBusy: true })).toBe('busy');
    expect(getImportActionDisabledReason({ ...enabled, isMutationPending: true })).toBe('busy');
  });

  it('explains scope and coordination blocks', () => {
    expect(getImportActionDisabledReason({ ...enabled, isScopeBlocked: true })).toBe('scope');
    expect(getImportActionDisabledReason({ ...enabled, isCoordinationBlocked: true })).toBe('coordination');
  });
});
