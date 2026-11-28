import { describe, expect, it, vi } from 'vitest';
import { photinoBridge } from '../../../shared/bridge/photinoBridge';
import type { PongResponse } from '../../../shared/contracts/generated';

describe('photinoBridge', () => {
  it('falls back to browser mock for ping when window.external is absent', async () => {
    const result = await photinoBridge.invoke<PongResponse>('ping');
    expect(result.status).toContain('ok');
    expect(result.version).toBeTruthy();
  });

  it('correlates request and response via window.external', async () => {
    let receiveCallback: ((msg: string) => void) | undefined;
    const sendMessage = vi.fn((rawRequest: string) => {
      const req = JSON.parse(rawRequest) as { id: string; method: string };
      const payload: PongResponse = {
        status: 'ok',
        serverTimestampUtc: '2026-11-28T00:00:00Z',
        version: '0.1.0',
      };
      receiveCallback?.(
        JSON.stringify({
          id: req.id,
          ok: true,
          payloadJson: JSON.stringify(payload),
        }),
      );
    });

    const originalExternal = window.external;
    Object.defineProperty(window, 'external', {
      configurable: true,
      writable: true,
      value: {
        sendMessage,
        receiveMessage: (cb: (msg: string) => void) => {
          receiveCallback = cb;
        },
      },
    });

    try {
      const response = await photinoBridge.invoke<PongResponse>('ping');
      expect(sendMessage).toHaveBeenCalledTimes(1);
      expect(response.status).toBe('ok');
      expect(response.version).toBe('0.1.0');
    } finally {
      Object.defineProperty(window, 'external', {
        configurable: true,
        writable: true,
        value: originalExternal,
      });
    }
  });
});
