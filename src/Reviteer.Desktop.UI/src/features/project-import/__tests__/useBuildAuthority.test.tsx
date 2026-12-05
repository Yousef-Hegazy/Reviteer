import type { ReactNode } from 'react';
import { QueryClientProvider } from '@tanstack/react-query';
import { act, renderHook, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import {
  useBuildAuthority,
  useCancelLocalBuildMutation,
  useReopenLocalBuildQaMutation,
} from '@/features/project-import/api/useBuildAuthority';
import { useBuildAuthorityStore } from '@/features/project-import/store/useBuildAuthorityStore';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import { photinoBridge } from '@/shared/bridge/photinoBridge';
import { createQueryClient } from '@/shared/query/queryClient';

const review = {
  intentId: 'intent-local-1',
  revision: 8,
  fingerprint: 'fingerprint-8',
  hasPartialContent: true,
  outputExists: false,
  hasBuildApproval: false,
  overwriteApproved: false,
  partialExportApproved: false,
};

const accepted = {
  intentId: review.intentId,
  jobId: 'job-local-1',
  status: 'Running',
  approvedRevision: review.revision,
  approvedFingerprint: review.fingerprint,
  deduplicated: false,
};

function createWrapper() {
  const client = createQueryClient();
  return ({ children }: { children: ReactNode }) => (
    <QueryClientProvider client={client}>{children}</QueryClientProvider>
  );
}

describe('local build authority UI boundary', () => {
  beforeEach(() => {
    useBuildAuthorityStore.getState().reset();
    useProjectImportStore.getState().resetProgress();
  });

  afterEach(() => vi.restoreAllMocks());

  it('reviews, approves, separately consents to partial export, starts, and reads status locally', async () => {
    const invoke = vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
      if (method === 'conversion.build.review') return review;
      if (method === 'conversion.build.approve' || method === 'conversion.build.partialExportConsent') {
        return {
          intentId: review.intentId,
          approvedRevision: review.revision,
          approvedFingerprint: review.fingerprint,
          overwriteApproved: false,
          partialExportApproved: method === 'conversion.build.partialExportConsent',
        };
      }
      if (method === 'conversion.build.startApproved') return accepted;
      if (method === 'conversion.build.status') {
        return {
          jobId: accepted.jobId,
          status: 'Completed',
          outcomeKind: 'Partial',
          progressPercent: 100,
          currentStage: 'Complete',
          totalPlanned: 4,
          totalCreated: 3,
          totalSkipped: 1,
          committedCounts: [{ passName: 'Walls', plannedCount: 4, createdCount: 3, skippedCount: 1 }],
          outputAvailable: true,
          outputFileExistsOnDisk: true,
          warnings: ['Unhosted opening: door-1'],
          errors: [],
          warningsTruncated: false,
          errorsTruncated: false,
        };
      }
      throw new Error(`Unexpected IPC method ${method}`);
    });
    const { result } = renderHook(() => useBuildAuthority(), { wrapper: createWrapper() });

    await act(async () => {
      await result.current.review.mutateAsync({ intentId: review.intentId, inputKey: 'local-input-key' });
    });
    await act(async () => {
      await result.current.start.mutateAsync({ intentId: review.intentId, inputKey: 'local-input-key' });
    });

    await waitFor(() => expect(useProjectImportStore.getState().jobStatus).toBe('completed'));
    expect(useProjectImportStore.getState().outcomeKind).toBe('partial');
    expect(useProjectImportStore.getState().percent).toBe(100);
    expect(useProjectImportStore.getState().warnings).toContain('Unhosted opening: door-1');
    expect(invoke.mock.calls.map(([method]) => method).slice(0, 5)).toEqual([
      'conversion.build.review',
      'conversion.build.review',
      'conversion.build.approve',
      'conversion.build.partialExportConsent',
      'conversion.build.startApproved',
    ]);
    expect(invoke).toHaveBeenCalledWith('conversion.build.approve', {
      intentId: review.intentId,
      expectedRevision: review.revision,
      expectedFingerprint: review.fingerprint,
      overwriteExisting: false,
    });
    expect(invoke).toHaveBeenCalledWith('conversion.build.partialExportConsent', {
      intentId: review.intentId,
      expectedRevision: review.revision,
      expectedFingerprint: review.fingerprint,
      allowPartialExport: true,
    });
    expect(invoke).toHaveBeenCalledWith('conversion.build.startApproved', {
      intentId: review.intentId,
      expectedRevision: review.revision,
      expectedFingerprint: review.fingerprint,
    });
    for (const [method, payload] of invoke.mock.calls) {
      if (String(method).startsWith('conversion.build.')) {
        expect(payload).not.toHaveProperty('outputPath');
        expect(payload).not.toHaveProperty('approvalToken');
      }
    }
  });

  it('forces a new review and does not approve when the revision changed', async () => {
    const changedReview = { ...review, revision: review.revision + 1, fingerprint: 'fingerprint-9' };
    const invoke = vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
      if (method === 'conversion.build.review') return review;
      if (method === 'conversion.build.approve') throw new Error('REVALIDATION_REQUIRED: Preview changed.');
      throw new Error(`Unexpected IPC method ${method}`);
    });
    const { result } = renderHook(() => useBuildAuthority(), { wrapper: createWrapper() });

    await act(async () => {
      await result.current.review.mutateAsync({ intentId: review.intentId, inputKey: 'local-input-key' });
    });
    invoke.mockImplementation(async (method) => {
      if (method === 'conversion.build.review') return changedReview;
      if (method === 'conversion.build.approve') throw new Error('REVALIDATION_REQUIRED: Preview changed.');
      throw new Error(`Unexpected IPC method ${method}`);
    });
    await act(async () => {
      await result.current.start.mutateAsync({ intentId: review.intentId, inputKey: 'local-input-key' }).catch(() => undefined);
    });

    expect(invoke).not.toHaveBeenCalledWith('conversion.build.approve', expect.anything());
    expect(invoke).not.toHaveBeenCalledWith('conversion.build.partialExportConsent', expect.anything());
    expect(invoke).not.toHaveBeenCalledWith('conversion.build.startApproved', expect.anything());
    expect(useProjectImportStore.getState().jobStatus).toBe('failed');
    expect(useBuildAuthorityStore.getState().review).toBeNull();
  });

  it('cancels and reopens a reviewed job through local IPC only', async () => {
    useBuildAuthorityStore.getState().beginReview(review.intentId, 'local-input-key');
    useBuildAuthorityStore.getState().setAccepted(accepted);
    useBuildAuthorityStore.getState().setStatus({
      jobId: accepted.jobId,
      status: 'Completed',
      outcomeKind: 'Succeeded',
      progressPercent: 100,
      totalPlanned: 1,
      totalCreated: 1,
      totalSkipped: 0,
      committedCounts: [],
      outputAvailable: true,
      warnings: [],
      errors: [],
      warningsTruncated: false,
      errorsTruncated: false,
    });
    useProjectImportStore.getState().startJob(accepted.jobId);
    const invoke = vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
      if (method === 'conversion.build.cancel') return { jobId: accepted.jobId, status: 'Cancelled', cancelled: true };
      if (method === 'conversion.qa.reopen') {
        return {
          jobScopeId: accepted.jobId,
          opened: true,
          parityStatus: 'Matched',
          is3DView: true,
          levelCount: 1,
          floorPlanCount: 1,
          sectionCount: 0,
          countChecks: [{ category: 'Walls', committedCount: 1, reopenedCount: 1, delta: 0 }],
          discrepancies: [],
          reopenedLevels: [{ name: 'Ground Floor', elevationMm: 300 }],
        };
      }
      throw new Error(`Unexpected IPC method ${method}`);
    });
    const wrapper = createWrapper();
    const { result: cancel } = renderHook(() => useCancelLocalBuildMutation(), { wrapper });
    const { result: reopen } = renderHook(() => useReopenLocalBuildQaMutation(), { wrapper });

    await act(async () => {
      await cancel.current.mutateAsync(accepted.jobId);
      await reopen.current.mutateAsync();
    });

    expect(invoke).toHaveBeenCalledWith('conversion.build.cancel', {
      intentId: review.intentId,
      approvedRevision: review.revision,
      approvedFingerprint: review.fingerprint,
    });
    expect(invoke).toHaveBeenCalledWith('conversion.qa.reopen', {
      intentId: review.intentId,
      approvedRevision: review.revision,
      approvedFingerprint: review.fingerprint,
    });
    expect(useBuildAuthorityStore.getState().qa?.reopenedLevels?.[0].elevationMm).toBe(300);
  });
});
