import '@/shared/i18n/i18n';
import i18n from '@/shared/i18n/i18n';
import { DirectionProvider } from '@radix-ui/react-direction';
import { QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { QaReportView } from '@/features/qa-reports/components/QaReportView';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import { useBuildAuthorityStore } from '@/features/project-import/store/useBuildAuthorityStore';
import { photinoBridge } from '@/shared/bridge/photinoBridge';
import { createQueryClient } from '@/shared/query/queryClient';
import { useShellStore } from '@/shared/stores/useShellStore';

describe('QaReportView local build evidence', () => {
  beforeEach(async () => {
    await i18n.changeLanguage('en');
    useShellStore.setState({ locale: 'en' });
    useProjectImportStore.setState({ outputPath: 'D:/models/Local-Model.rvt' });
    useBuildAuthorityStore.getState().reset();
    useBuildAuthorityStore.setState({
      accepted: {
        intentId: 'intent-local-qa',
        jobId: 'job-local-qa',
        status: 'Completed',
        approvedRevision: 11,
        approvedFingerprint: 'qa-fingerprint-11',
        deduplicated: false,
      },
      status: {
        jobId: 'job-local-qa',
        status: 'Completed',
        outcomeKind: 'Partial',
        progressPercent: 100,
        currentStage: 'Complete',
        totalPlanned: 10,
        totalCreated: 8,
        totalSkipped: 2,
        committedCounts: [],
        outputAvailable: true,
        warnings: [],
        errors: [],
        warningsTruncated: false,
        errorsTruncated: false,
      },
      qa: null,
    });
  });

  it('reopens through local authority and displays committed versus saved counts and levels', async () => {
    const invoke = vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
      if (method === 'conversion.qa.reopen') {
        return {
          jobScopeId: 'scope-local-qa',
          opened: true,
          parityStatus: 'Matched',
          is3DView: false,
          visibleElementCount: 10,
          levelCount: 2,
          floorPlanCount: 2,
          sectionCount: 0,
          countChecks: [{ category: 'Walls', committedCount: 5, reopenedCount: 5, delta: 0 }],
          discrepancies: [],
          reopenedLevels: [
            { name: 'Ground Floor', elevationMm: 0 },
            { name: 'First Floor', elevationMm: 3600 },
          ],
        };
      }
      throw new Error(`Unexpected IPC method: ${method}`);
    });

    render(
      <DirectionProvider dir="ltr">
        <QueryClientProvider client={createQueryClient()}>
          <QaReportView />
        </QueryClientProvider>
      </DirectionProvider>,
    );

    expect(screen.getByRole('status')).toHaveTextContent('Reopened model evidence is not available yet.');
    fireEvent.click(screen.getByRole('button', { name: 'Open model in Revit' }));

    expect(await screen.findByText('Matched')).toBeInTheDocument();
    expect(screen.getByText('Planned')).toBeInTheDocument();
    expect(screen.getByText('Created')).toBeInTheDocument();
    expect(screen.getByText('Skipped')).toBeInTheDocument();
    expect(screen.getByText('Ground Floor')).toBeInTheDocument();
    expect(screen.getByText('First Floor')).toBeInTheDocument();
    expect(screen.getByText('3,600 mm')).toBeInTheDocument();

    await waitFor(() => expect(invoke).toHaveBeenCalledWith('conversion.qa.reopen', {
      intentId: 'intent-local-qa',
      approvedRevision: 11,
      approvedFingerprint: 'qa-fingerprint-11',
    }));
    expect(invoke.mock.calls.every(([, payload]) => !('outputPath' in (payload as Record<string, unknown>)))).toBe(true);
  });

  it('states when local build output cannot be reopened for QA', () => {
    useBuildAuthorityStore.setState({
      status: {
        ...useBuildAuthorityStore.getState().status!,
        outputAvailable: false,
      },
    });

    render(
      <DirectionProvider dir="ltr">
        <QueryClientProvider client={createQueryClient()}>
          <QaReportView />
        </QueryClientProvider>
      </DirectionProvider>,
    );

    expect(screen.getByRole('status')).toHaveTextContent('Reopened model evidence is unavailable for this build.');
    expect(screen.queryByRole('button', { name: 'Open model in Revit' })).not.toBeInTheDocument();
  });
});
