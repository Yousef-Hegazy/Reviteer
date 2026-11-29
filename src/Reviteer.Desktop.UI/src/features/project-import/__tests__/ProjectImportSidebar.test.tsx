import '@/shared/i18n/i18n';
import { DirectionProvider } from '@radix-ui/react-direction';
import { QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { AmberExceptionDrawer } from '@/features/preflight-exceptions/components/AmberExceptionDrawer';
import { PreflightStatusTrigger } from '@/features/preflight-exceptions/components/PreflightStatusTrigger';
import { usePreflightStore } from '@/features/preflight-exceptions/store/usePreflightStore';
import { ProjectImportSidebar } from '@/features/project-import/components/ProjectImportSidebar';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import { previewFixture } from '@/features/viewport-3d/api/previewFixture';
import { photinoBridge } from '@/shared/bridge/photinoBridge';
import { createQueryClient } from '@/shared/query/queryClient';
import { TooltipProvider } from '@/shared/ui/tooltip';

if (typeof globalThis.ResizeObserver === 'undefined') {
  globalThis.ResizeObserver = class ResizeObserver {
    observe() {}
    unobserve() {}
    disconnect() {}
  };
}

function renderSidebar(withDrawer = false) {
  const client = createQueryClient();
  return render(
    <DirectionProvider dir="ltr">
      <QueryClientProvider client={client}>
        <TooltipProvider>
          <ProjectImportSidebar />
          {withDrawer && (
            <>
              <PreflightStatusTrigger />
              <AmberExceptionDrawer />
            </>
          )}
        </TooltipProvider>
      </QueryClientProvider>
    </DirectionProvider>,
  );
}

describe('ProjectImportSidebar', () => {
  beforeEach(() => {
    usePreflightStore.getState().resetAll();
    usePreflightStore.setState({ drawerOpen: false, activeTier: 'tier1' });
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

  it('explains how to connect Revit instead of showing the pipe error', () => {
    useProjectImportStore.setState({jobStatus: 'failed', error: 'REVIT_NOT_CONNECTED'});
    renderSidebar();
    expect(screen.getByText('Revit 2027 isn’t connected yet')).toBeInTheDocument();
    expect(screen.getByText('Open Autodesk Revit 2027 on this PC.')).toBeInTheDocument();
    expect(screen.getByRole('button', {name: 'Check Connection / Retry'})).toBeInTheDocument();
    expect(screen.queryByText(/pipe/i)).not.toBeInTheDocument();
  });

  it('keeps sidebar 340px wide with wrapping inline banner and opens right-hand drawer from all triggers', async () => {
    let mapped = false;
    const validateSpy = vi.fn(() => ({
      valid: true,
      warnings: mapped ? [] : ['Unmapped layer: A-WALL-TEMP', 'Unmapped layer: S-COLM'],
      errors: [],
    }));
    const startSpy = vi.fn(() => ({ id: 'job-unlocked' }));

    vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
      if (method === 'profiles.list') {
        throw new Error("No browser mock registered for IPC method 'profiles.list'.");
      }
      if (method === 'conversion.validate') {
        return validateSpy();
      }
      if (method === 'conversion.getPreview') {
        return previewFixture;
      }
      if (method === 'preflight.getDiagnostics') {
        return mapped
          ? {
              readyCount: 2,
              amberCount: 0,
              redCount: 0,
              items: [
                {
                  id: 'w-1-0',
                  elementId: 'w-1',
                  cadLayer: 'A-WALL-TEMP',
                  severity: 'green',
                  reasonCode: 'READY',
                  suggestedCategory: 'Walls',
                  suggestedFamily: 'Basic Wall: Exterior 200mm',
                  levelName: 'Level 01 Ground',
                  defaultHeightMm: 3200,
                  defaultSillMm: 0,
                },
                {
                  id: 'c-1-1',
                  elementId: 'c-1',
                  cadLayer: 'S-COLM',
                  severity: 'green',
                  reasonCode: 'READY',
                  suggestedCategory: 'Columns',
                  suggestedFamily: 'Concrete-Rectangular-Column 400x400',
                  levelName: 'Level 01 Ground',
                  defaultHeightMm: 3200,
                  defaultSillMm: 0,
                },
              ],
            }
          : {
              readyCount: 0,
              amberCount: 2,
              redCount: 0,
              items: [
                {
                  id: 'w-1-0',
                  elementId: 'w-1',
                  cadLayer: 'A-WALL-TEMP',
                  severity: 'amber',
                  reasonCode: 'UNMAPPED_LAYER',
                  suggestedCategory: 'Walls',
                  suggestedFamily: '',
                  levelName: 'Level 01 Ground',
                  defaultHeightMm: 3200,
                  defaultSillMm: 0,
                },
                {
                  id: 'c-1-1',
                  elementId: 'c-1',
                  cadLayer: 'S-COLM',
                  severity: 'amber',
                  reasonCode: 'UNMAPPED_LAYER',
                  suggestedCategory: 'Columns',
                  suggestedFamily: '',
                  levelName: 'Level 01 Ground',
                  defaultHeightMm: 3200,
                  defaultSillMm: 0,
                },
              ],
            };
      }
      if (method === 'preflight.applyOverrides') {
        mapped = true;
        return true;
      }
      if (method === 'conversion.start') {
        return startSpy();
      }
      if (method === 'conversion.poll') {
        return {
          id: 'job-unlocked',
          status: 'completed',
          progress: [{ stage: 'Complete', percent: 100 }],
          result: {
            build: { succeeded: true, outputRvtPath: 'output/test.rvt', passes: [], warnings: [], errors: [], elapsedMs: 50 },
            warnings: [],
          },
          error: null,
        };
      }
      return true;
    });

    renderSidebar(true);

    const sidebar = screen.getByLabelText('Project import');
    expect(sidebar.className).toContain('w-[340px]');
    expect(sidebar.className).toContain('shrink-0');
    expect(sidebar.className).toContain('overflow-x-hidden');

    fireEvent.drop(screen.getByTestId('cad-dropzone'), {
      dataTransfer: {
        files: [new File(['dwg'], 'MultiLayer.dwg', { type: 'application/octet-stream' })],
      },
    });
    expect(await screen.findByText('MultiLayer.dwg')).toBeInTheDocument();
    await waitFor(() => expect(screen.getByText('Units: mm')).toBeInTheDocument());

    fireEvent.click(screen.getByRole('button', { name: /Validate/i }));

    const noMappedText = await screen.findByText(/No layers are mapped to Revit elements yet/i);
    expect(noMappedText.className).toContain('whitespace-normal');
    expect(noMappedText.className).toContain('break-words');

    const reviewBtn = screen.getByRole('button', { name: /2 unmapped layers — Review & Map/i });
    const openMapperBtn = screen.getByRole('button', { name: 'Open Layer Mapper' });
    expect(openMapperBtn).toBeInTheDocument();

    // 1. Clicking Review & Map opens right-hand drawer
    fireEvent.click(reviewBtn);
    const dialog = await screen.findByRole('dialog');
    expect(dialog.className).toContain('right-0');

    // Close drawer and verify Convert & Build (when Ready === 0) also opens drawer instead of starting job
    fireEvent.click(screen.getByRole('button', { name: 'Close' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    fireEvent.click(screen.getByRole('button', { name: /Convert & Build/i }));
    expect(await screen.findByRole('dialog')).toBeInTheDocument();
    expect(startSpy).not.toHaveBeenCalled();

    // Close drawer and verify top-right Exceptions badge opens drawer
    fireEvent.click(screen.getByRole('button', { name: 'Close' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    fireEvent.click(screen.getByRole('button', { name: /2 Exceptions/i }));
    expect(await screen.findByRole('dialog')).toBeInTheDocument();

    // Bulk-apply suggested mappings -> Ready > 0 and Convert & Build proceeds
    fireEvent.click(screen.getByRole('button', { name: 'Accept Suggested Mappings' }));
    await waitFor(() => expect(screen.getByText('2 Ready')).toBeInTheDocument());

    fireEvent.click(screen.getByRole('button', { name: 'Close' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    fireEvent.click(screen.getByRole('button', { name: /Convert & Build/i }));
    await waitFor(() => expect(startSpy).toHaveBeenCalledTimes(1));
  });

  it('collapses repeated Unhosted opening warnings into a single summary line', () => {
    useProjectImportStore.setState({
      jobStatus: 'completed',
      percent: 100,
      warnings: [
        'Unhosted opening: opening-000001',
        'Unhosted opening: opening-000002',
        'Unhosted opening: opening-000003',
        'Unhosted opening: opening-000004',
        'Unhosted opening: opening-000005',
        'Unhosted opening: opening-000006',
        'Unhosted opening: opening-000007',
        'Unhosted opening: opening-000008',
        '2 CAD hatch layers defaulted',
      ],
    });

    renderSidebar();

    expect(
      screen.getByText('8 unhosted openings — skipped or review in Exceptions'),
    ).toBeInTheDocument();
    expect(screen.getByText('2 CAD hatch layers defaulted')).toBeInTheDocument();
    expect(screen.queryByText(/opening-000001/)).not.toBeInTheDocument();
    expect(screen.queryByText(/opening-000008/)).not.toBeInTheDocument();
  });
});
