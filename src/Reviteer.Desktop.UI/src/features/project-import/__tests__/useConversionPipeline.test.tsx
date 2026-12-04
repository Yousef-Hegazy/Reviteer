import type { ReactNode } from 'react';
import { QueryClientProvider } from '@tanstack/react-query';
import { act, renderHook, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import {
  useCancelConversionMutation,
  useCancelValidationMutation,
  useConversionPollQuery,
  useCurrentConversionRequest,
  useStartConversionMutation,
  useValidateConversionMutation,
} from '@/features/project-import/api/useConversionPipeline';
import {
  useApplyTier1OverrideMutation,
  useExcludeElementsMutation,
  usePreflightValidationState,
} from '@/features/preflight-exceptions/api/usePreflightExceptions';
import { useFirmProfilesQuery } from '@/features/project-import/api/useFirmProfilesQuery';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import { photinoBridge } from '@/shared/bridge/photinoBridge';
import { createQueryClient } from '@/shared/query/queryClient';
import { useShellStore } from '@/shared/stores/useShellStore';

function createWrapper() {
  const client = createQueryClient();
  return ({ children }: { children: ReactNode }) => (
    <QueryClientProvider client={client}>{children}</QueryClientProvider>
  );
}

describe('project-import IPC hooks', () => {
  beforeEach(() => {
    useShellStore.setState({ arabicCadNormalization: true });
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

  it('runs conversion.validate mutation and stores warnings separately from build completion', async () => {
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
    expect(useProjectImportStore.getState().jobStatus).toBe('validated');
    expect(useProjectImportStore.getState().runMode).toBe('validation');
    expect(useProjectImportStore.getState().validatedInputKey).toContain('C:/cad/Plan.dwg');
    expect(useProjectImportStore.getState().warnings).toEqual(['Unmapped layer: A-ANNO']);
  });

  it('prevents duplicate concurrent conversion.start submissions', async () => {
    let resolveStart: ((value: { id: string }) => void) | undefined;
    const startSpy = vi.fn(
      () =>
        new Promise<{ id: string }>((resolve) => {
          resolveStart = resolve;
        }),
    );
    vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
      if (method === 'conversion.start') {
        return startSpy();
      }
      throw new Error(`Unexpected IPC method ${method}`);
    });

    const wrapper = createWrapper();
    const { result: firstHook } = renderHook(() => useStartConversionMutation(), { wrapper });
    const { result: secondHook } = renderHook(() => useStartConversionMutation(), { wrapper });

    const request = {
      cadPaths: ['C:/cad/Plan.dwg'],
      profilePath: 'profiles/riyadh-villa-sbc1101.json',
      templatePath: 'templates/Starter_Metric.rte',
      outputPath: 'output/Plan.rvt',
    };

    let firstPromise: Promise<unknown> | undefined;
    let secondPromise: Promise<unknown> | undefined;
    await act(async () => {
      firstPromise = firstHook.current.mutateAsync(request);
      secondPromise = secondHook.current.mutateAsync(request).catch((e: unknown) => e);
    });

    expect(startSpy).toHaveBeenCalledTimes(1);
    const secondResult = await secondPromise;
    expect(secondResult).toBeInstanceOf(Error);

    await act(async () => {
      resolveStart?.({ id: 'job-once' });
      await firstPromise;
    });
    expect(useProjectImportStore.getState().jobStatus).toBe('running');
    expect(useProjectImportStore.getState().jobId).toBe('job-once');
  });

  it('ignores a late conversion.poll response after cancellation', async () => {
    let resolvePoll: ((value: unknown) => void) | undefined;
    vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
      if (method === 'conversion.poll') {
        return new Promise((resolve) => {
          resolvePoll = resolve;
        });
      }
      if (method === 'conversion.cancel') {
        return true;
      }
      throw new Error(`Unexpected IPC method ${method}`);
    });

    const wrapper = createWrapper();
    useProjectImportStore.getState().startJob('job-late-poll', 100);
    renderHook(() => useConversionPollQuery(), { wrapper });
    const { result: cancelHook } = renderHook(() => useCancelConversionMutation(), { wrapper });

    await waitFor(() => expect(resolvePoll).toBeDefined());

    await act(async () => {
      await cancelHook.current.mutateAsync('job-late-poll');
    });
    expect(useProjectImportStore.getState().jobStatus).toBe('cancelled');

    await act(async () => {
      resolvePoll?.({
        id: 'job-late-poll',
        status: 'failed',
        progress: [{ stage: 'Complete', percent: 100 }],
        result: null,
        error: 'NO_MAPPED_ELEMENTS',
      });
    });

    expect(useProjectImportStore.getState().jobStatus).toBe('cancelled');
    expect(useProjectImportStore.getState().error).toBeNull();
  });

  it('forwards arabicCadNormalization setting into conversion request and invalidates prior validation when toggled', async () => {
    useShellStore.setState({ arabicCadNormalization: true });
    vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
      if (method === 'profiles.list') {
        throw new Error("No browser mock registered for IPC method 'profiles.list'.");
      }
      if (method === 'conversion.validate') {
        return { valid: true, warnings: [], errors: [] };
      }
      throw new Error(`Unexpected IPC method ${method}`);
    });

    useProjectImportStore.getState().addFiles([
      {
        id: 'c:/cad/plan.dwg::10',
        name: 'Plan.dwg',
        path: 'C:/cad/Plan.dwg',
        sizeBytes: 10,
        kind: 'dwg',
        role: 'primary',
        status: 'ready',
      },
    ]);

    const wrapper = createWrapper();
    const { result } = renderHook(
      () => ({
        current: useCurrentConversionRequest(),
        validation: usePreflightValidationState(),
        validate: useValidateConversionMutation(),
      }),
      { wrapper },
    );

    await waitFor(() => expect(result.current.current.request?.arabicCadNormalization).toBe(true));

    await act(async () => {
      if (result.current.current.request) {
        await result.current.validate.mutateAsync(result.current.current.request);
      }
    });
    expect(result.current.validation.hasValidatedCurrentInputs).toBe(true);
    expect(result.current.validation.needsValidation).toBe(false);

    act(() => {
      useShellStore.getState().setArabicCadNormalization(false);
    });

    await waitFor(() => expect(result.current.current.request?.arabicCadNormalization).toBe(false));
    expect(result.current.validation.hasValidatedCurrentInputs).toBe(false);
    expect(result.current.validation.needsValidation).toBe(true);
  });

  it('orders rapid mapping mutations, skips redundant validate on host revision ack, and cancels validation cleanly', async () => {
    const previousSend = window.external.sendMessage;
    window.external.sendMessage = vi.fn();
    const callOrder: string[] = [];
    let releaseFirstOverride!: () => void;

    vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
      callOrder.push(method);
      if (method === 'profiles.list') return [];
      if (method === 'conversion.validate') {
        return { valid: true, warnings: [], errors: [], revision: 1, fingerprint: 'fp-1' };
      }
      if (method === 'preflight.applyOverride') {
        await new Promise<void>((resolve) => {
          releaseFirstOverride = resolve;
        });
        return { ok: true, revision: 2, fingerprint: 'fp-2', warnings: [] };
      }
      if (method === 'preflight.excludeElements') {
        return { ok: true, revision: 3, fingerprint: 'fp-3', warnings: [] };
      }
      return true;
    });

    try {
      useProjectImportStore.getState().addFiles([
        {
          id: 'c:/cad/plan.dwg::10',
          name: 'Plan.dwg',
          path: 'C:/cad/Plan.dwg',
          sizeBytes: 10,
          kind: 'dwg',
          role: 'primary',
          status: 'ready',
        },
      ]);

      const wrapper = createWrapper();
      const { result } = renderHook(
        () => ({
          current: useCurrentConversionRequest(),
          validate: useValidateConversionMutation(),
          cancelValidate: useCancelValidationMutation(),
          applyOverride: useApplyTier1OverrideMutation(),
          excludeElements: useExcludeElementsMutation(),
        }),
        { wrapper },
      );

      await act(async () => {
        await result.current.validate.mutateAsync(result.current.current.request!);
      });
      expect(useProjectImportStore.getState().hostPreviewRevision).toBe(1);

      let p1!: Promise<unknown>;
      let p2!: Promise<unknown>;
      act(() => {
        p1 = result.current.applyOverride.mutateAsync({
          elementId: 'e1',
          cadLayer: 'A-WALL',
          applyToLayer: true,
          category: 'Walls',
          family: 'Basic Wall',
          levelName: 'Level 1',
          heightMm: 3000,
          sillMm: 0,
        });
        p2 = result.current.excludeElements.mutateAsync(['e2']);
      });

      await waitFor(() => expect(callOrder).toContain('preflight.applyOverride'));
      // Second mutation must wait in FIFO order until first finishes
      expect(callOrder).not.toContain('preflight.excludeElements');

      await act(async () => {
        releaseFirstOverride();
        await Promise.all([p1, p2]);
      });

      expect(callOrder.filter((m) => m === 'conversion.validate')).toHaveLength(1);
      expect(callOrder.indexOf('preflight.applyOverride')).toBeLessThan(callOrder.indexOf('preflight.excludeElements'));
      expect(useProjectImportStore.getState().hostPreviewRevision).toBe(3);
      expect(useProjectImportStore.getState().reviewedFingerprint).toBe('fp-3');

      // Cancel in-flight validation bumps revision and clears preview
      act(() => {
        useProjectImportStore.getState().startValidation('k1');
      });
      await act(async () => {
        await result.current.cancelValidate.mutateAsync();
      });
      expect(useProjectImportStore.getState().jobStatus).toBe('cancelled');
      expect(callOrder).toContain('conversion.clearPreview');
    } finally {
      window.external.sendMessage = previousSend;
    }
  });
});
