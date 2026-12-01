import '@/shared/i18n/i18n';
import { DirectionProvider } from '@radix-ui/react-direction';
import { QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { ProjectImportSidebar } from '@/features/project-import/components/ProjectImportSidebar';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import { usePreflightStore } from '@/features/preflight-exceptions/store/usePreflightStore';
import { photinoBridge } from '@/shared/bridge/photinoBridge';
import type { CadCoordinationDecision, InspectCadCoordinationRequest } from '@/shared/contracts/generated';
import { createQueryClient } from '@/shared/query/queryClient';
import { TooltipProvider } from '@/shared/ui/tooltip';

if (typeof globalThis.ResizeObserver === 'undefined') {
  globalThis.ResizeObserver = class ResizeObserver {
    observe() {}
    unobserve() {}
    disconnect() {}
  };
}

function renderSidebar() {
  const client = createQueryClient();
  return render(
    <DirectionProvider dir="ltr">
      <QueryClientProvider client={client}>
        <TooltipProvider>
          <ProjectImportSidebar />
        </TooltipProvider>
      </QueryClientProvider>
    </DirectionProvider>,
  );
}

function makeDecision(
  overrides: Partial<CadCoordinationDecision> = {},
): CadCoordinationDecision {
  return {
    canBuild: true,
    requiresCoordinateAlignment: false,
    sharedOriginMm: { x: 0, y: 0, z: 0 },
    trueNorthAngleDeg: 0,
    alignmentStatus: 'Resolved',
    blockingReasons: [],
    files: [
      {
        fileId: 'f0',
        fileName: 'Unitless_Plan.dxf',
        path: 'Unitless_Plan.dxf',
        role: 'PrimaryPlan',
        detectedInsUnits: 0,
        detectedUnitLabel: 'unitless',
        unitStatus: 'UnitlessNeedsScale',
        suggestedMillimetersPerUnit: 1000,
        effectiveMillimetersPerUnit: 1,
        unitEvidence: 'unitless (explicit scale required)',
        sampleWidthsInDrawingUnits: [0.9],
        extentMinDrawingUnits: null,
        extentMaxDrawingUnits: null,
        alignmentStatus: 'Resolved',
        alignmentMethod: 'Identity',
        transform: {
          millimetersPerUnit: 1,
          sourceOriginMm: { x: 0, y: 0, z: 0 },
          targetOffsetMm: { x: 0, y: 0, z: 0 },
          rotationDeg: 0,
          isRebased: false,
          sourceInsUnits: 0,
          unitEvidence: 'unitless (explicit scale required)',
        },
        knownDistanceCheck: null,
        xrefCount: 0,
        resolvedXrefCount: 0,
        blockingReasons: ['Unitless drawing requires explicit scale confirmation.'],
        levelName: null,
        elevationMm: 0,
      },
    ],
    xrefDiagnostics: [],
    ...overrides,
  };
}

describe('CAD coordination pre-build UI', () => {
  beforeEach(() => {
    usePreflightStore.getState().resetAll();
    useProjectImportStore.setState({
      activeTab: 'import',
      isCollapsed: false,
      isRulesSheetOpen: false,
      files: [],
      coordinationDecision: null,
      requireCoordinateAlignment: false,
      editingCoordinationFileId: null,
      selectedProfileId: 'riyadh-villa-sbc1101',
      outputPath: 'output/Reviteer_Model.rvt',
    });
    useProjectImportStore.getState().resetProgress();
  });

  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('shows blocking unit/alignment decision before Build and unblocks once known-distance scale is applied', async () => {
    vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method, payload) => {
      if (method === 'profiles.list') {
        throw new Error("No browser mock registered for IPC method 'profiles.list'.");
      }
      if (method === 'coordination.inspect') {
        const req = payload as InspectCadCoordinationRequest;
        const ov = req.overrides?.[0];
        const resolvedScale =
          ov?.explicitMillimetersPerUnit ??
          (ov?.knownDistanceCheck?.applyDerivedScale ? ov.knownDistanceCheck.impliedMillimetersPerUnit : null);
        if (!resolvedScale) {
          return makeDecision({
            canBuild: false,
            alignmentStatus: 'Blocked',
            blockingReasons: ['Unitless drawing requires explicit scale confirmation.'],
          });
        }
        return makeDecision({
          canBuild: true,
          alignmentStatus: 'Resolved',
          sharedOriginMm: { x: 467500000, y: 2732100000, z: ov?.elevationMm ?? 0 },
          trueNorthAngleDeg: -(ov?.rotationDeg ?? 0),
          blockingReasons: [],
          files: [
            {
              ...makeDecision().files[0],
              unitStatus: 'KnownDistanceVerified',
              effectiveMillimetersPerUnit: resolvedScale,
              unitEvidence: `known-distance check (${resolvedScale} mm/unit)`,
              blockingReasons: [],
            },
          ],
        });
      }
      return true;
    });

    renderSidebar();

    const dropzone = screen.getByTestId('cad-dropzone');
    const file = new File(['dxf'], 'Unitless_Plan.dxf', { type: 'application/octet-stream' });
    fireEvent.drop(dropzone, { dataTransfer: { files: [file] } });

    expect(await screen.findByTestId('coordination-decision-card')).toBeInTheDocument();
    expect(await screen.findByText('Alignment Blocked')).toBeInTheDocument();
    expect(screen.getByText(/Unitless drawing requires explicit scale confirmation/i)).toBeInTheDocument();

    const buildButton = screen.getByRole('button', { name: /Convert & Build/i });
    expect(buildButton).toBeDisabled();

    // Open coordination sheet via Resolve button and apply known-distance check (10 units = 10000 mm -> 1000 mm/unit)
    fireEvent.click(screen.getByRole('button', { name: 'Resolve' }));
    expect(await screen.findByText('CAD Coordination & Scale')).toBeInTheDocument();

    fireEvent.change(screen.getByLabelText('Measured (drawing units)'), { target: { value: '10' } });
    fireEvent.change(screen.getByLabelText('Known length (mm)'), { target: { value: '10000' } });
    fireEvent.click(screen.getByRole('button', { name: 'Apply Derived Scale' }));

    fireEvent.change(screen.getByLabelText('Elevation Z (mm)'), { target: { value: '620000' } });
    fireEvent.change(screen.getByLabelText('Rotation (deg)'), { target: { value: '15' } });
    fireEvent.click(screen.getByRole('button', { name: 'Done' }));

    await waitFor(() => expect(screen.getByText('Verified')).toBeInTheDocument());
    expect(screen.getByText(/Shared Origin: E 467500000/i)).toBeInTheDocument();
    expect(screen.getByText(/True North: -15.00°/i)).toBeInTheDocument();
    expect(buildButton).not.toBeDisabled();
  });
});
