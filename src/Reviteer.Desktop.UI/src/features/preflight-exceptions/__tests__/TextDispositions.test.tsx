import '@/shared/i18n/i18n';
import i18n from '@/shared/i18n/i18n';
import { DirectionProvider } from '@radix-ui/react-direction';
import { QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { PREFLIGHT_QUERY_KEY } from '@/features/preflight-exceptions/api/usePreflightExceptions';
import { AmberExceptionDrawer } from '@/features/preflight-exceptions/components/AmberExceptionDrawer';
import { usePreflightStore } from '@/features/preflight-exceptions/store/usePreflightStore';
import type { PreflightDiagnosticsSnapshot } from '@/features/preflight-exceptions/types';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import { useViewportStore } from '@/features/viewport-3d/store/useViewportStore';
import { photinoBridge } from '@/shared/bridge/photinoBridge';
import { createQueryClient } from '@/shared/query/queryClient';
import { useShellStore } from '@/shared/stores/useShellStore';

if (typeof globalThis.ResizeObserver === 'undefined') {
  globalThis.ResizeObserver = class ResizeObserver {
    observe() {}
    unobserve() {}
    disconnect() {}
  };
}

describe('TextDispositions in AmberExceptionDrawer', () => {
  beforeEach(async () => {
    await i18n.changeLanguage('en');
    useShellStore.setState({ locale: 'en' });
    usePreflightStore.getState().resetAll();
    usePreflightStore.setState({ drawerOpen: true });
    useViewportStore.getState().clearPreviewState();
    useProjectImportStore.setState({
      files: [],
      selectedProfileId: 'riyadh-villa-sbc1101',
      outputPath: 'output/Reviteer_Model.rvt',
      validatedInputKey: null,
      validationRevision: 0,
      importRevision: 0,
      jobStatus: 'idle',
      error: null,
    });
  });

  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('shows original & normalized bilingual text, flags, renamed bulk ignore counts, and reversible dispositions', async () => {
    const snapshot: PreflightDiagnosticsSnapshot = {
      readyCount: 1,
      amberCount: 1,
      redCount: 0,
      textReviewCount: 2,
      buildSummary: {
        levels: 1,
        walls: 1,
        doors: 0,
        windows: 0,
        columns: 0,
        floors: 0,
        rooms: 0,
        textNotes: 0,
        totalElements: 1,
        buildableGeometryCount: 1,
        missingCategories: ['Doors', 'Windows', 'Columns', 'Floors', 'Rooms'],
      },
      items: [
        {
          id: 'ign-1',
          elementId: 'txt-shx',
          cadLayer: 'TEXT',
          severity: 'amber',
          reasonCode: 'UNMAPPED_LAYER',
          suggestedCategory: 'Ignore',
          suggestedFamily: '',
          levelName: 'Level 1',
          defaultHeightMm: 3000,
          defaultSillMm: 0,
        },
      ],
      textItems: [
        {
          id: 'txt-shx',
          sourceEntityId: 'txt-shx',
          cadLayer: 'TEXT',
          sourceKind: 'TEXT',
          text: 'plhL',
          originalText: 'plhL',
          position: { x: 1000, y: 2000, z: 0 },
          rotationDeg: 90,
          heightMm: 200,
          horizontalAlignment: 'Left',
          verticalAlignment: 'Baseline',
          disposition: 'ReferenceOnly',
          fontName: 'xarb.shx',
          diagnosticCode: 'UNSUPPORTED_FONT',
          diagnosticDetail: "Unsupported legacy Arabic SHX font 'xarb.shx'.",
          hasEntityOverride: false,
          levelName: 'Level 1',
        },
        {
          id: 'txt-ar',
          sourceEntityId: 'txt-ar',
          cadLayer: 'A-ROOM',
          sourceKind: 'ATTRIB',
          tagName: 'ROOM_NAME',
          text: 'مجلس 101',
          originalText: 'ﻣﺠﻠﺲ 101',
          position: { x: 4000, y: 2000, z: 0 },
          rotationDeg: 45,
          heightMm: 250,
          horizontalAlignment: 'Center',
          verticalAlignment: 'Middle',
          disposition: 'RoomLabel',
          reviewFlag: 'OUTSIDE_ROOM_BOUNDARY',
          reviewDetail: 'Label is outside all confirmed room boundaries.',
          hasEntityOverride: true,
          levelName: 'Level 1',
        },
      ],
    };

    const invokeSpy = vi.spyOn(photinoBridge, 'invoke').mockRejectedValue(new Error('browser fallback'));
    const client = createQueryClient();
    client.setQueryData(PREFLIGHT_QUERY_KEY, snapshot);

    render(
      <DirectionProvider dir="ltr">
        <QueryClientProvider client={client}>
          <AmberExceptionDrawer />
        </QueryClientProvider>
      </DirectionProvider>,
    );

    // Renamed bulk ignore button states effect and shows affected counts
    expect(
      await screen.findByRole('button', { name: /Exclude 1 non-building layers from Revit \(1 elements\)/i }),
    ).toBeInTheDocument();

    // Expand Text & Labels section
    const toggleBtn = screen.getByRole('button', { name: /Text & Labels \(2\)/i });
    fireEvent.click(toggleBtn);

    expect(await screen.findByText('plhL')).toBeInTheDocument();
    expect(screen.getByText('Unsupported font')).toBeInTheDocument();
    expect(screen.getByText('مجلس 101')).toBeInTheDocument();
    expect(screen.getByText(/Original:\s*ﻣﺠﻠﺲ 101/)).toBeInTheDocument();
    expect(screen.getByText('Outside room boundary')).toBeInTheDocument();

    // Revert entity override on txt-ar -> resets disposition to ReferenceOnly
    fireEvent.click(screen.getByRole('button', { name: 'Revert' }));
    await waitFor(() => {
      expect(invokeSpy).toHaveBeenCalledWith(
        'preflight.resetTextDisposition',
        { elementId: 'txt-ar', cadLayer: 'A-ROOM', applyToLayer: false },
        120_000,
      );
    });
  });
});
