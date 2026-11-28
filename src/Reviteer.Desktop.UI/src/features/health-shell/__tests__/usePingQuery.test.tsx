import type { ReactNode } from 'react';
import { QueryClientProvider } from '@tanstack/react-query';
import { renderHook, waitFor } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { photinoBridge } from '@/shared/bridge/photinoBridge';
import { createQueryClient } from '@/shared/query/queryClient';
import { usePingQuery } from '@/features/health-shell/api/usePingQuery';

describe('usePingQuery', () => {
  it('caches ping response in TanStack QueryClient', async () => {
    const spy = vi.spyOn(photinoBridge, 'invoke').mockResolvedValue({
      status: 'ok',
      serverTimestampUtc: '2026-11-28T00:00:00Z',
      version: '0.1.0',
    });

    const client = createQueryClient();
    const wrapper = ({ children }: { children: ReactNode }) => (
      <QueryClientProvider client={client}>{children}</QueryClientProvider>
    );

    const { result } = renderHook(() => usePingQuery(), { wrapper });

    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(result.current.data?.status).toBe('ok');
    expect(spy).toHaveBeenCalledTimes(1);

    // Second consumer with same QueryClient uses cached data without re-invoking
    const { result: secondResult } = renderHook(() => usePingQuery(), { wrapper });
    await waitFor(() => expect(secondResult.current.isSuccess).toBe(true));
    expect(spy).toHaveBeenCalledTimes(1);

    spy.mockRestore();
  });
});
