import '@/shared/i18n/i18n';
import { QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { ProjectImportSidebar } from '@/features/project-import/components/ProjectImportSidebar';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import { photinoBridge } from '@/shared/bridge/photinoBridge';
import { createQueryClient } from '@/shared/query/queryClient';
import { TooltipProvider } from '@/shared/ui/tooltip';

function renderSidebar() {
  const client = createQueryClient();
  return render(
    <QueryClientProvider client={client}>
      <TooltipProvider>
        <ProjectImportSidebar />
      </TooltipProvider>
    </QueryClientProvider>,
  );
}

describe('ProjectImportSidebar', () => {
  beforeEach(() => {
    useProjectImportStore.setState({
      activeTab: 'import',
      isCollapsed: false,
      isRulesSheetOpen: false,
      files: [],
      selectedProfileId: 'riyadh-villa-sbc1101',
      outputPath: 'output/Reviteer_Model.rvt',
    });
    useProjectImportStore.getState().resetProgress();
  });

  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('accepts dropped DWG/DXF files, shows status badges, and starts conversion', async () => {
    vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
      if (method === 'profiles.list') {
        throw new Error("No browser mock registered for IPC method 'profiles.list'.");
      }
      if (method === 'conversion.start') {
        return { id: 'job-ui-1' };
      }
      if (method === 'conversion.poll') {
        return {
          id: 'job-ui-1',
          status: 'completed',
          progress: [{ stage: 'Complete', percent: 100 }],
          result: {
            build: {
              succeeded: true,
              outputRvtPath: 'output/Ground_Floor_Plan.rvt',
              passes: [],
              warnings: [],
              errors: [],
              elapsedMs: 150,
            },
            warnings: ['2 CAD hatch layers defaulted'],
          },
          error: null,
        };
      }
      return true;
    });

    renderSidebar();

    const dropzone = screen.getByTestId('cad-dropzone');
    const dwgFile = new File(['dwg-bytes'], 'Ground_Floor_Plan.dwg', { type: 'application/octet-stream' });
    const xrefFile = new File(['xref'], 'XREF_Structural_Grid.dxf', { type: 'application/octet-stream' });

    fireEvent.drop(dropzone, {
      dataTransfer: {
        files: [dwgFile, xrefFile],
      },
    });

    expect(await screen.findByText('Ground_Floor_Plan.dwg')).toBeInTheDocument();
    expect(screen.getByText('XREF_Structural_Grid.dxf')).toBeInTheDocument();
    expect(screen.getByText('Ready')).toBeInTheDocument();
    expect(screen.getByText('XREF Linked')).toBeInTheDocument();

    // Profile metadata appears once without duplicated values
    await waitFor(() => expect(screen.getByText('Units: mm')).toBeInTheDocument());
    expect(screen.getByText('Starter_Metric.rte')).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: /Convert & Build/i }));

    await waitFor(() => expect(screen.getByText('100%')).toBeInTheDocument());
    expect(screen.getByText('2 CAD hatch layers defaulted')).toBeInTheDocument();
  });

  it('collapses and expands the sidebar cleanly', () => {
    renderSidebar();

    fireEvent.click(screen.getByRole('button', { name: 'Collapse sidebar' }));
    expect(screen.queryByTestId('cad-dropzone')).not.toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: 'Expand sidebar' }));
    expect(screen.getByTestId('cad-dropzone')).toBeInTheDocument();
  });
});
