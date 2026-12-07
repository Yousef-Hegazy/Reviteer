import i18n from '@/shared/i18n/i18n';
import { DirectionProvider } from '@radix-ui/react-direction';
import { QueryClientProvider } from '@tanstack/react-query';
import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { ProjectImportSidebar } from '@/features/project-import/components/ProjectImportSidebar';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import { usePreflightStore } from '@/features/preflight-exceptions/store/usePreflightStore';
import { photinoBridge } from '@/shared/bridge/photinoBridge';
import type { CadCoordinationDecision, InspectCadCoordinationRequest } from '@/shared/contracts/generated';
import { createQueryClient } from '@/shared/query/queryClient';
import { useShellStore } from '@/shared/stores/useShellStore';
import { TooltipProvider } from '@/shared/ui/tooltip';

if (typeof globalThis.ResizeObserver === 'undefined') {
  globalThis.ResizeObserver = class ResizeObserver {
    observe() {}
    unobserve() {}
    disconnect() {}
  };
}

if (typeof Element !== 'undefined' && !Element.prototype.scrollIntoView) {
  Element.prototype.scrollIntoView = () => {};
}

function renderSidebar(dir: 'ltr' | 'rtl' = 'ltr') {
  const client = createQueryClient();
  return render(
    <DirectionProvider dir={dir}>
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

function knownDistanceReply(
  method: string,
  payload: unknown,
  inspectRequests: InspectCadCoordinationRequest[],
) {
  if (method === 'profiles.list') {
    throw new Error("No browser mock registered for IPC method 'profiles.list'.");
  }
  if (method === 'coordination.inspect') {
    const req = payload as InspectCadCoordinationRequest;
    inspectRequests.push(req);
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
}

function dropUnitlessPlan() {
  const dropzone = screen.getByTestId('cad-dropzone');
  const file = new File(['dxf'], 'Unitless_Plan.dxf', { type: 'application/octet-stream' });
  fireEvent.drop(dropzone, { dataTransfer: { files: [file] } });
}

describe('CAD coordination pre-build UI', () => {
  beforeEach(async () => {
    await i18n.changeLanguage('en');
    useShellStore.getState().setLocale('en');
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

  it('shows blocking unit/alignment decision before Build', async () => {
    const inspectRequests: InspectCadCoordinationRequest[] = [];
    vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method, payload) =>
      knownDistanceReply(method, payload, inspectRequests),
    );

    renderSidebar();
    dropUnitlessPlan();

    expect(await screen.findByTestId('coordination-decision-card')).toBeInTheDocument();
    await waitFor(() => expect(inspectRequests.at(-1)?.profilePath).toBe('profiles/riyadh-villa-sbc1101.json'));
    expect(await screen.findByText('Alignment Blocked')).toBeInTheDocument();
    expect(screen.getByText(/Unitless drawing requires explicit scale confirmation/i)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Convert & Build/i })).toBeDisabled();
  });

  it('shows a one-line status with localized per-file text and keeps raw evidence in the details sheet (FE-43)', async () => {
    const inspectRequests: InspectCadCoordinationRequest[] = [];
    vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method, payload) =>
      knownDistanceReply(method, payload, inspectRequests),
    );

    renderSidebar();
    dropUnitlessPlan();

    const card = await screen.findByTestId('coordination-decision-card');
    expect(await screen.findByTestId('coordination-summary-line')).toHaveTextContent('Units or alignment need your attention');
    expect(card).not.toHaveTextContent('unitless (explicit scale required)');
    expect(card).not.toHaveTextContent('Identity');

    fireEvent.click(screen.getByRole('button', { name: 'Review details' }));
    const sheet = await screen.findByTestId('coordination-evidence-sheet');
    expect(sheet).toHaveTextContent('unitless (explicit scale required)');
    expect(sheet).toHaveTextContent('No shift needed');
  });

  it('unblocks Build once known-distance scale is applied in the coordination sheet', async () => {
    const inspectRequests: InspectCadCoordinationRequest[] = [];
    vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method, payload) =>
      knownDistanceReply(method, payload, inspectRequests),
    );

    renderSidebar();
    dropUnitlessPlan();
    expect(await screen.findByText('Alignment Blocked')).toBeInTheDocument();

    // Open coordination sheet via Resolve and apply known-distance check (10 units = 10000 mm -> 1000 mm/unit)
    fireEvent.click(screen.getByRole('button', { name: 'Resolve' }));
    expect(await screen.findByRole('heading', { name: 'Units & Alignment' })).toBeInTheDocument();

    fireEvent.change(screen.getByLabelText('Measured (drawing units)'), { target: { value: '10' } });
    fireEvent.change(screen.getByLabelText('Known length (mm)'), { target: { value: '10000' } });
    fireEvent.click(screen.getByRole('button', { name: 'Apply Derived Scale' }));

    fireEvent.change(screen.getByLabelText('Elevation Z (mm)'), { target: { value: '620000' } });
    fireEvent.change(screen.getByLabelText('Rotation (deg)'), { target: { value: '15' } });
    fireEvent.click(screen.getByRole('button', { name: 'Done' }));

    await waitFor(() => expect(screen.getByText('Verified')).toBeInTheDocument());
    expect(screen.getByText(/Shared Origin: E 467500000/i)).toBeInTheDocument();
    expect(screen.getByText(/True North: -15.00°/i)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Convert & Build/i })).not.toBeDisabled();
  });

  it('re-inspects coordination with the new profile when the profile changes', async () => {
    const inspectRequests: InspectCadCoordinationRequest[] = [];
    vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method, payload) =>
      knownDistanceReply(method, payload, inspectRequests),
    );

    renderSidebar();
    dropUnitlessPlan();
    await waitFor(() => expect(inspectRequests.at(-1)?.profilePath).toBe('profiles/riyadh-villa-sbc1101.json'));

    act(() => useProjectImportStore.getState().selectProfile('ksa-commercial-metric'));
    await waitFor(() => expect(inspectRequests.at(-1)?.profilePath).toBe('profiles/ksa-commercial-metric.json'));
  });

  it('previews level assignments, datum sources, and allows region role overrides in the coordination sheet', async () => {
    vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method, payload) => {
      if (method === 'profiles.list') return [];
      if (method === 'coordination.inspect') {
        const req = payload as InspectCadCoordinationRequest;
        const region2Override = req.overrides?.[0]?.regions?.find((r) => r.regionId === 'region-2');
        return makeDecision({
          canBuild: true,
          alignmentStatus: 'Resolved',
          blockingReasons: [],
          files: [
            {
              ...makeDecision().files[0],
              fileName: 'Multi_Region.dxf',
              path: 'Multi_Region.dxf',
              unitStatus: 'Verified',
              effectiveMillimetersPerUnit: 1,
              unitEvidence: '$INSUNITS=4 (mm)',
              blockingReasons: [],
            },
          ],
          regions: [
            {
              regionId: 'region-1',
              filePath: 'Multi_Region.dxf',
              fileName: 'Multi_Region.dxf',
              role: 'Storey',
              roleConfidence: 'Confident',
              sampleText: 'GROUND FLOOR',
              elementCount: 12,
              boundsMinMm: { x: 0, y: 0 },
              boundsMaxMm: { x: 6000, y: 4000 },
              assignedLevelName: 'Ground Floor',
              assignedElevationMm: 0,
              datumSource: 'Section/Elevation evidence: +0.00',
            },
            {
              regionId: 'region-2',
              filePath: 'Multi_Region.dxf',
              fileName: 'Multi_Region.dxf',
              role: (region2Override?.role as 'Storey' | 'SectionElevation') ?? 'Storey',
              roleConfidence: 'Confident',
              sampleText: 'SECTION A-A',
              elementCount: 8,
              boundsMinMm: { x: 20000, y: 0 },
              boundsMaxMm: { x: 26000, y: 4000 },
              assignedLevelName: region2Override?.levelName ?? 'First Floor',
              assignedElevationMm: 3600,
              datumSource: 'Profile default (+3600 mm)',
            },
          ],
          levelAssignments: [
            {
              levelId: 'level-1',
              levelName: 'Ground Floor',
              elevationMm: 0,
              floorToFloorHeightMm: 3600,
              floorRole: 'Ground',
              sourceFileName: 'Multi_Region.dxf',
              sourceRegionId: 'region-1',
              datumSource: 'Extracted',
              datumEvidence: 'Section/Elevation: +0.00',
              alignmentMethod: 'RegionBounds',
              usesProfileDefault: false,
              alignmentResidualMm: 0,
              isAmbiguousAlignment: false,
            },
            {
              levelId: 'level-2',
              levelName: region2Override?.levelName ?? 'First Floor',
              elevationMm: 3600,
              floorToFloorHeightMm: 3200,
              floorRole: 'Typical',
              sourceFileName: 'Multi_Region.dxf',
              sourceRegionId: 'region-2',
              datumSource: 'ProfileDefault',
              datumEvidence: 'Profile default (+3600 mm floor-to-floor)',
              alignmentMethod: 'RegionBounds',
              usesProfileDefault: true,
              alignmentResidualMm: 0,
              isAmbiguousAlignment: false,
            },
          ],
        });
      }
      return true;
    });

    renderSidebar();

    const dropzone = screen.getByTestId('cad-dropzone');
    const file = new File(['dxf'], 'Multi_Region.dxf', { type: 'application/octet-stream' });
    fireEvent.drop(dropzone, { dataTransfer: { files: [file] } });

    const preview = await screen.findByTestId('level-assignments-preview');
    expect(preview).toBeInTheDocument();
    expect(screen.getByText(/Ground Floor · 0\.00 m \(height 3\.60 m\)/i)).toBeInTheDocument();
    expect(screen.getByText('Evidence')).toBeInTheDocument();
    expect(screen.getByText('Profile Default')).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: /Units & Alignment/i }));
    expect(await screen.findByTestId('coordination-regions-section')).toBeInTheDocument();

    const region2Level = screen.getByLabelText('Level for region-2');
    fireEvent.change(region2Level, { target: { value: 'Mezzanine' } });
    fireEvent.click(screen.getByRole('button', { name: 'Done' }));

    await waitFor(() =>
      expect(screen.getByText(/Mezzanine · 3\.60 m \(height /i)).toBeInTheDocument(),
    );
  });

  it('explains uncertain region roles before Build and opens Edit role sheet', async () => {
    vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
      if (method === 'profiles.list') return [];
      if (method === 'coordination.inspect') {
        return makeDecision({
          canBuild: true,
          alignmentStatus: 'Resolved',
          blockingReasons: [],
          files: [
            {
              ...makeDecision().files[0],
              fileName: 'Ambiguous_Regions.dxf',
              path: 'Ambiguous_Regions.dxf',
              unitStatus: 'Verified',
              effectiveMillimetersPerUnit: 1,
              unitEvidence: '$INSUNITS=4 (mm)',
              blockingReasons: [],
            },
          ],
          regions: [
            {
              regionId: 'region-1',
              filePath: 'Ambiguous_Regions.dxf',
              fileName: 'Ambiguous_Regions.dxf',
              role: 'Storey',
              sampleText: 'No title',
              elementCount: 14,
              boundsMinMm: { x: 0, y: 0 },
              boundsMaxMm: { x: 5000, y: 5000 },
              roleConfidence: 'Uncertain',
              roleEvidence: 'No explicit title and sparse geometry.',
              roleUncertaintyReason: 'No explicit plan or elevation title detected; confirm role before building.',
            },
          ],
        });
      }
      return true;
    });

    renderSidebar();
    const dropzone = screen.getByTestId('cad-dropzone');
    const file = new File(['dxf'], 'Ambiguous_Regions.dxf', { type: 'application/octet-stream' });
    fireEvent.drop(dropzone, { dataTransfer: { files: [file] } });

    const alert = await screen.findByTestId('uncertain-roles-alert');
    expect(alert).toBeInTheDocument();
    expect(alert).toHaveTextContent(/Uncertain region roles/i);
    expect(alert).toHaveTextContent(/No explicit plan or elevation title detected/i);

    fireEvent.click(screen.getByRole('button', { name: 'Edit role' }));
    expect(await screen.findByText('Uncertain role')).toBeInTheDocument();
  });

  it('uses a bounded flex scroll container, exposes visible Units & Alignment triggers, opens per-file warnings, and returns focus on close', async () => {
    vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
      if (method === 'profiles.list') return [];
      if (method === 'coordination.inspect') {
        return makeDecision({
          canBuild: false,
          alignmentStatus: 'Blocked',
          blockingReasons: ['Plan_A.dxf is unitless.'],
          files: [
            {
              ...makeDecision().files[0],
              fileId: 'f0',
              fileName: 'Plan_A.dxf',
              path: 'Plan_A.dxf',
              unitStatus: 'UnitlessNeedsScale',
              blockingReasons: ['Plan_A.dxf is unitless.'],
            },
            {
              ...makeDecision().files[0],
              fileId: 'f1',
              fileName: 'Plan_B.dxf',
              path: 'Plan_B.dxf',
              unitStatus: 'Verified',
              effectiveMillimetersPerUnit: 1,
              unitEvidence: '$INSUNITS=4 (mm)',
              blockingReasons: [],
            },
          ],
          regions: [
            {
              regionId: 'region-b1',
              filePath: 'Plan_B.dxf',
              fileName: 'Plan_B.dxf',
              role: 'Storey',
              sampleText: 'SECTION B-B',
              elementCount: 10,
              boundsMinMm: { x: 0, y: 0 },
              boundsMaxMm: { x: 5000, y: 5000 },
              roleConfidence: 'Uncertain',
              roleUncertaintyReason: 'Confirm Plan_B region role.',
            },
          ],
        });
      }
      return true;
    });

    renderSidebar();
    const dropzone = screen.getByTestId('cad-dropzone');
    fireEvent.drop(dropzone, {
      dataTransfer: {
        files: [
          new File(['a'], 'Plan_A.dxf', { type: 'application/octet-stream' }),
          new File(['b'], 'Plan_B.dxf', { type: 'application/octet-stream' }),
        ],
      },
    });

    const rowTriggerB = await screen.findByRole('button', { name: 'Units & Alignment (Plan_B.dxf)' });
    expect(rowTriggerB).toHaveTextContent('Units & Alignment');
    rowTriggerB.focus();
    fireEvent.click(rowTriggerB);

    const dialog = await screen.findByRole('dialog');
    expect(dialog.className).toContain('overflow-hidden');
    expect(dialog.className).toContain('max-h-dvh');
    expect(screen.getByRole('heading', { name: 'Units & Alignment' })).toBeInTheDocument();
    expect(dialog).toHaveTextContent('Plan_B.dxf');

    const body = screen.getByTestId('coordination-sheet-body');
    expect(body.className).toContain('min-h-0');
    expect(body.className).toContain('flex-1');
    expect(body.className).toContain('overflow-y-auto');
    expect(body).toHaveAttribute('tabindex', '0');

    fireEvent.click(screen.getByRole('button', { name: 'Done' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    await waitFor(() => expect(rowTriggerB).toHaveFocus());

    // Direct action next to uncertain region warning opens Plan_B.dxf and restores focus on Escape
    const editRoleBtn = screen.getByRole('button', { name: 'Edit role' });
    editRoleBtn.focus();
    fireEvent.click(editRoleBtn);
    const secondDialog = await screen.findByRole('dialog');
    expect(secondDialog).toHaveTextContent('Plan_B.dxf');
    fireEvent.keyDown(secondDialog, { key: 'Escape' });
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    await waitFor(() => expect(editRoleBtn).toHaveFocus());
  });

  it.each<{ locale: 'en' | 'ar'; dir: 'ltr' | 'rtl'; triggerLabel: string; doneLabel: string }>([
    { locale: 'en', dir: 'ltr', triggerLabel: 'Units & Alignment (Multi_4_Regions.dxf)', doneLabel: 'Done' },
    { locale: 'ar', dir: 'rtl', triggerLabel: 'الوحدات والمحاذاة (Multi_4_Regions.dxf)', doneLabel: 'تم' },
  ])('lets user reach Region 4, set it to Section / Elevation, click Done, and revalidate ($locale)', async ({
    locale,
    dir,
    triggerLabel,
    doneLabel,
  }) => {
    await i18n.changeLanguage(locale);
    useShellStore.getState().setLocale(locale);

    const inspectRequests: InspectCadCoordinationRequest[] = [];
    vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method, payload) => {
      if (method === 'profiles.list') return [];
      if (method === 'coordination.inspect') {
        const req = payload as InspectCadCoordinationRequest;
        inspectRequests.push(req);
        const r4Override = req.overrides?.[0]?.regions?.find((r) => r.regionId === 'region-4');
        return makeDecision({
          canBuild: true,
          alignmentStatus: 'Resolved',
          blockingReasons: [],
          files: [
            {
              ...makeDecision().files[0],
              fileName: 'Multi_4_Regions.dxf',
              path: 'Multi_4_Regions.dxf',
              unitStatus: 'Verified',
              effectiveMillimetersPerUnit: 1,
              unitEvidence: '$INSUNITS=4 (mm)',
              blockingReasons: [],
            },
          ],
          regions: ['region-1', 'region-2', 'region-3', 'region-4'].map((id) => ({
            regionId: id,
            filePath: 'Multi_4_Regions.dxf',
            fileName: 'Multi_4_Regions.dxf',
            role: id === 'region-4' && r4Override?.role ? r4Override.role : 'Storey',
            sampleText: id === 'region-4' ? 'ELEVATION 1' : id.toUpperCase(),
            elementCount: 10,
            boundsMinMm: { x: 0, y: 0 },
            boundsMaxMm: { x: 4000, y: 4000 },
            roleConfidence: id === 'region-4' && !r4Override?.role ? 'Uncertain' : 'Confident',
          })),
        });
      }
      return true;
    });

    renderSidebar(dir);
    fireEvent.drop(screen.getByTestId('cad-dropzone'), {
      dataTransfer: {
        files: [new File(['dxf'], 'Multi_4_Regions.dxf', { type: 'application/octet-stream' })],
      },
    });

    const trigger = await screen.findByRole('button', { name: triggerLabel });
    trigger.focus();
    fireEvent.click(trigger);

    expect(await screen.findByTestId('coordination-regions-section')).toBeInTheDocument();
    const region4Select = screen.getByLabelText(
      locale === 'ar' ? 'دور المنطقة region-4' : 'Role for region-4',
    );
    fireEvent.click(region4Select);
    const secElevOption = await screen.findByRole('option', {
      name: locale === 'ar' ? 'مقطع / واجهة' : 'Section / Elevation',
    });
    fireEvent.click(secElevOption);

    fireEvent.click(screen.getByRole('button', { name: doneLabel }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    await waitFor(() => expect(trigger).toHaveFocus());

    await waitFor(() => {
      const latest = inspectRequests[inspectRequests.length - 1];
      const r4 = latest?.overrides?.[0]?.regions?.find((r) => r.regionId === 'region-4');
      expect(r4?.role).toBe('SectionElevation');
    });
  });
});
