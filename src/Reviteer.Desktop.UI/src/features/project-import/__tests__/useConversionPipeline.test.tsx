import type { ReactNode } from 'react';
import { QueryClientProvider } from '@tanstack/react-query';
import { act, renderHook, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import {
  useCancelConversionMutation,
  useConversionPollQuery,
  useStartConversionMutation,
  useValidateConversionMutation,
} from '@/features/project-import/api/useConversionPipeline';
import { useFirmProfilesQuery } from '@/features/project-import/api/useFirmProfilesQuery';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import { photinoBridge } from '@/shared/bridge/photinoBridge';
import { createQueryClient } from '@/shared/query/queryClient';

function createWrapper() {
  const client = createQueryClient();
  return ({ children }: { children: ReactNode }) => (
    <QueryClientProvider client={client}>{children}</QueryClientProvider>
  );
}

describe('project-import IPC hooks', () => {
  beforeEach(() => {
    useProjectImportStore.getState().resetProgress();
  });

  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('loads FirmProfiles via profiles.list IPC and falls back when browser mock is absent', async () => {
    const invokeSpy = vi
      .spyOn(photinoBridge, 'invoke')
      .mockRejectedValueOnce(new Error("No browser mock registered for IPC method 'profiles.list'."));

    const { result } = renderHook(() => useFirmProfilesQuery(), {
      wrapper: createWrapper(),
    });

    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(result.current.data?.length).toBeGreaterThan(0);
    expect(invokeSpy).toHaveBeenCalledWith('profiles.list');
  });

  it('starts, polls, and completes a conversion job through Photino IPC', async () => {
    const invokeSpy = vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
      if (method === 'conversion.start') {
        return { id: 'job-42' };
      }
      if (method === 'conversion.poll') {
        return {
          id: 'job-42',
          status: 'completed',
          progress: [{ stage: 'Complete', percent: 100 }],
          result: {
            build: {
              succeeded: true,
              outputRvtPath: 'output/Plan.rvt',
              passes: [],
              warnings: [],
              errors: [],
              elapsedMs: 420,
            },
            warnings: [],
          },
          error: null,
        };
      }
      throw new Error(`Unexpected IPC method ${method}`);
    });

    const wrapper = createWrapper();
    const { result: startHook } = renderHook(() => useStartConversionMutation(), { wrapper });
    renderHook(() => useConversionPollQuery(), { wrapper });

    await act(async () => {
      await startHook.current.mutateAsync({
        cadPaths: ['C:/cad/Plan.dwg'],
        profilePath: 'profiles/riyadh-villa-sbc1101.json',
        templatePath: 'templates/Starter_Metric.rte',
        outputPath: 'output/Plan.rvt',
      });
    });

    await waitFor(() => expect(useProjectImportStore.getState().jobStatus).toBe('completed'));
    expect(useProjectImportStore.getState().percent).toBe(100);
    expect(invokeSpy).toHaveBeenCalledWith('conversion.start', {
      cadPaths: ['C:/cad/Plan.dwg'],
      profilePath: 'profiles/riyadh-villa-sbc1101.json',
      templatePath: 'templates/Starter_Metric.rte',
      outputPath: 'output/Plan.rvt',
    });
    expect(invokeSpy).toHaveBeenCalledWith('conversion.poll', { id: 'job-42' });
  });

  it('cancels an active conversion job via conversion.cancel', async () => {
    const invokeSpy = vi.spyOn(photinoBridge, 'invoke').mockResolvedValue(true);
    useProjectImportStore.getState().startJob('job-99');

    const { result } = renderHook(() => useCancelConversionMutation(), {
      wrapper: createWrapper(),
    });

    await act(async () => {
      await result.current.mutateAsync('job-99');
    });

    expect(invokeSpy).toHaveBeenCalledWith('conversion.cancel', { id: 'job-99' });
    expect(useProjectImportStore.getState().jobStatus).toBe('cancelled');
  });

  it('runs conversion.validate mutation and stores warnings', async () => {
    const invokeSpy = vi.spyOn(photinoBridge, 'invoke').mockResolvedValue({
      valid: true,
      warnings: ['Unmapped layer: A-ANNO'],
      errors: [],
    });

    const { result } = renderHook(() => useValidateConversionMutation(), {
      wrapper: createWrapper(),
    });

    await act(async () => {
      await result.current.mutateAsync({
        cadPaths: ['C:/cad/Plan.dwg'],
        profilePath: 'profiles/riyadh-villa-sbc1101.json',
        templatePath: null,
        outputPath: 'output/Plan.rvt',
      });
    });

    expect(invokeSpy).toHaveBeenCalledWith('conversion.validate', expect.any(Object), 120_000);
    expect(useProjectImportStore.getState().jobStatus).toBe('completed');
    expect(useProjectImportStore.getState().warnings).toEqual(['Unmapped layer: A-ANNO']);
  });
});
