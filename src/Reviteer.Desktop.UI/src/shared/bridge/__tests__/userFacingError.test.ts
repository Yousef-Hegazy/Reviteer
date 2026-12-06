import { describe, expect, it } from 'vitest';
import { IpcTimeoutError } from '@/shared/bridge/photinoBridge';
import { describeUserFacingError } from '@/shared/bridge/userFacingError';

const t = (key: string) => `[${key}]`;

describe('describeUserFacingError (FE-26)', () => {
  it('maps an IPC timeout to the localized timeout message and keeps raw text as detail', () => {
    const error = new IpcTimeoutError('conversion.validate', 120000);

    expect(describeUserFacingError(error, 'errors.unexpected', t)).toEqual({
      message: '[errors.ipcTimeout]',
      detail: "IPC request 'conversion.validate' timed out after 120000ms.",
    });
  });

  it('never shows raw error text as the message for unknown errors', () => {
    const result = describeUserFacingError(new Error('ENOENT: /secret/path'), 'viewport.states.loadErrorDesc', t);

    expect(result.message).toBe('[viewport.states.loadErrorDesc]');
    expect(result.message).not.toContain('ENOENT');
    expect(result.detail).toBe('ENOENT: /secret/path');
  });

  it('handles worker error strings and empty errors', () => {
    expect(describeUserFacingError('worker crashed', 'viewport.states.workerErrorDesc', t).detail).toBe('worker crashed');
    expect(describeUserFacingError('', 'errors.unexpected', t).detail).toBeNull();
    expect(describeUserFacingError(undefined, 'errors.unexpected', t)).toEqual({
      message: '[errors.unexpected]',
      detail: null,
    });
  });
});
