import '@/shared/i18n/i18n';
import i18n from '@/shared/i18n/i18n';
import { QueryClientProvider } from '@tanstack/react-query';
import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { ViewportCanvas } from '@/features/viewport-3d/components/ViewportCanvas';
import { useViewportStore } from '@/features/viewport-3d/store/useViewportStore';
import type { GeometryRequest, GeometryResponse } from '@/features/viewport-3d/workers/geometryBuilder';
import { DEFAULT_FIRM_PROFILES } from '@/features/project-import/api/presets';
import {
  buildConversionRequest,
  getConversionInputKey,
} from '@/features/project-import/api/projectImportIpc';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import { photinoBridge } from '@/shared/bridge/photinoBridge';
import { createQueryClient } from '@/shared/query/queryClient';
import { useShellStore } from '@/shared/stores/useShellStore';

vi.mock('@react-three/fiber', () => ({
  Canvas: ({ children }: { children?: ReactNode }) => <div data-testid="r3f-canvas">{children}</div>,
}));

vi.mock('@/features/viewport-3d/components/ViewportScene', () => ({
  ViewportScene: () => <div data-testid="viewport-scene" />,
}));

vi.mock('@/features/preflight-exceptions/components/AmberExceptionDrawer', () => ({
  AmberExceptionDrawer: () => null,
}));

vi.mock('@/features/preflight-exceptions/components/PreflightStatusTrigger', () => ({
  PreflightStatusTrigger: () => null,
}));

class MockWorker {
  static instances: MockWorker[] = [];
  onmessage: ((event: MessageEvent) => void) | null = null;
  posted: GeometryRequest[] = [];

  constructor() {
    MockWorker.instances.push(this);
  }

  postMessage(data: GeometryRequest) {
    this.posted.push(data);
  }

  terminate() {}

  emitResponse(data: GeometryResponse) {
    this.onmessage?.({ data } as MessageEvent);
  }
}

describe('ViewportLabelsOverlay', () => {
  beforeEach(async () => {
    MockWorker.instances = [];
    vi.stubGlobal('Worker', MockWorker);
    await i18n.changeLanguage('en');
    useShellStore.setState({ locale: 'en', cameraMode: '2d' });
    useViewportStore.getState().clearPreviewState();
    useViewportStore.setState({ labels: true });
    const files = [{ id: 'f-1', name: 'floor.dxf', path: 'C:/cad/floor.dxf', sizeBytes: 120, kind: 'dxf' as const, role: 'primary' as const, status: 'ready' as const }];
    const req = buildConversionRequest(files, DEFAULT_FIRM_PROFILES, 'riyadh-villa-sbc1101', 'C:/cad/floor.rvt', true);
    const inputKey = getConversionInputKey(req);
    useProjectImportStore.setState({
      files,
      selectedProfileId: 'riyadh-villa-sbc1101',
      outputPath: 'C:/cad/floor.rvt',
      activeInputKey: inputKey,
      validatedInputKey: inputKey,
      validationRevision: 1,
      importRevision: 1,
      jobStatus: 'idle',
      error: null,
    });
  });

  afterEach(() => {
    vi.unstubAllGlobals();
    vi.restoreAllMocks();
  });

  it('renders readable bilingual 2D labels with rotation, selects on click, and toggles visibility', async () => {
    vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
      if (method === 'profiles.list') return DEFAULT_FIRM_PROFILES;
      if (method !== 'conversion.getPreview') throw new Error(`No browser mock registered for IPC method '${method}'.`);
      return {
      revision: 1,
      rawCadGraph: {
        layers: [{ name: 'TEXT', colorIndex: 3, isVisible: true }],
        entities: [],
        blocks: [],
        textLabels: [
          {
            id: 'txt-ar',
            sourceEntityId: 'txt-ar',
            layer: 'TEXT',
            sourceKind: 'TEXT',
            text: 'مجلس 101',
            position: { x: 1000, y: 1000, z: 0 },
            rotationDeg: 90,
            heightMm: 260,
            horizontalAlignment: 'Center',
            verticalAlignment: 'Middle',
            disposition: 'ExportTextNote',
          },
          {
            id: 'attr-en',
            sourceEntityId: 'ins-1',
            layer: 'A-ROOM',
            sourceKind: 'ATTRIB',
            text: 'BEDROOM',
            position: { x: 3000, y: 2000, z: 0 },
            rotationDeg: 135,
            heightMm: 220,
            horizontalAlignment: 'Left',
            verticalAlignment: 'Baseline',
            disposition: 'ReferenceOnly',
          },
          {
            id: 'txt-ignored',
            sourceEntityId: 'txt-ignored',
            layer: 'TEXT',
            sourceKind: 'TEXT',
            text: 'HIDDEN',
            position: { x: 500, y: 500, z: 0 },
            rotationDeg: 0,
            heightMm: 200,
            horizontalAlignment: 'Left',
            verticalAlignment: 'Baseline',
            disposition: 'Ignore',
          },
        ],
      },
      semanticModel: {
        levels: [{ id: 'level-1', name: 'Level 1', elevationMm: 0 }],
        walls: [],
        openings: [],
        floorSlabs: [],
        rooms: [],
        columns: [],
      },
      };
    });

    render(
      <QueryClientProvider client={createQueryClient()}>
        <ViewportCanvas />
      </QueryClientProvider>,
    );

    await waitFor(() => expect(MockWorker.instances).toHaveLength(1));
    const worker = MockWorker.instances[0];
    await act(async () => {
      worker.emitResponse({
        id: worker.posted[0].id,
        cad: {},
        walls: {},
        columns: {},
        textLabels: worker.posted[0].textLabels,
        bounds: { minX: 0, maxX: 4000, minZ: 0, maxZ: 4000 },
      });
    });

    const arLabel = await screen.findByTestId('viewport-label-txt-ar');
    expect(arLabel).toHaveTextContent('مجلس 101');
    expect(arLabel).toHaveAttribute('dir', 'auto');
    expect(arLabel).toHaveAttribute('data-rotation', '90');
    expect(arLabel.style.transform).toContain('rotate(-90.00deg)');

    const attrLabel = screen.getByTestId('viewport-label-attr-en');
    expect(attrLabel).toHaveTextContent('BEDROOM');
    expect(attrLabel.style.transform).toContain('rotate(-135.00deg)');

    expect(screen.queryByTestId('viewport-label-txt-ignored')).not.toBeInTheDocument();

    fireEvent.click(attrLabel);
    expect(useViewportStore.getState().selected).toBe('ins-1');

    // Toggle Labels off -> overlay unmounts cleanly
    const toggleLabelsInViewMenu = () => {
      fireEvent.keyDown(screen.getByRole('button', { name: 'View' }), { key: 'Enter' });
      fireEvent.click(screen.getByRole('menuitemcheckbox', { name: 'Labels' }));
    };
    toggleLabelsInViewMenu();
    expect(useViewportStore.getState().labels).toBe(false);
    expect(screen.queryByTestId('viewport-labels-overlay')).not.toBeInTheDocument();

    // Toggle Labels back on -> overlay returns
    toggleLabelsInViewMenu();
    expect(await screen.findByTestId('viewport-labels-overlay')).toBeInTheDocument();
  });
});
