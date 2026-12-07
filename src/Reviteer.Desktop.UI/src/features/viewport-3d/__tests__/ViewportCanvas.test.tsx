import '@/shared/i18n/i18n';
import { QueryClientProvider } from '@tanstack/react-query';
import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { previewFixture, type ViewportPreview } from '@/features/viewport-3d/api/previewFixture';
import { PREVIEW_CHUNK_BYTES, PREVIEW_IPC_TIMEOUT_MS } from '@/features/viewport-3d/api/useViewportModelQuery';
import { ViewportCanvas } from '@/features/viewport-3d/components/ViewportCanvas';
import { useViewportStore } from '@/features/viewport-3d/store/useViewportStore';
import type { GeometryRequest, GeometryResponse } from '@/features/viewport-3d/workers/geometryBuilder';
import { DEFAULT_FIRM_PROFILES } from '@/features/project-import/api/presets';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import { photinoBridge } from '@/shared/bridge/photinoBridge';
import i18n from '@/shared/i18n/i18n';
import { createQueryClient } from '@/shared/query/queryClient';
import { useShellStore } from '@/shared/stores/useShellStore';

vi.mock('@react-three/fiber', () => ({
  Canvas: ({ children }: { children?: ReactNode }) => (
    <div data-testid="r3f-canvas">{children}</div>
  ),
}));

vi.mock('@/features/viewport-3d/components/ViewportScene', () => ({
  ViewportScene: ({ data }: { data: GeometryResponse; preview: ViewportPreview }) => (
    <div data-testid="viewport-scene" data-geometry-id={data.id} />
  ),
}));

vi.mock('@/features/preflight-exceptions/components/AmberExceptionDrawer', () => ({
  AmberExceptionDrawer: () => null,
}));

vi.mock('@/features/preflight-exceptions/components/PreflightStatusTrigger', () => ({
  PreflightStatusTrigger: () => <div data-testid="preflight-trigger" />,
}));

class MockWorker {
  static instances: MockWorker[] = [];
  onmessage: ((event: MessageEvent) => void) | null = null;
  onerror: ((event: ErrorEvent) => void) | null = null;
  onmessageerror: ((event: MessageEvent) => void) | null = null;
  posted: GeometryRequest[] = [];
  terminated = false;

  constructor() {
    MockWorker.instances.push(this);
  }

  postMessage(data: GeometryRequest) {
    this.posted.push(data);
  }

  terminate() {
    this.terminated = true;
  }

  emitResponse(data: unknown) {
    this.onmessage?.({ data } as MessageEvent);
  }

  emitError(message: string) {
    this.onerror?.({ message } as ErrorEvent);
  }

  emitMessageError() {
    this.onmessageerror?.({} as MessageEvent);
  }
}

function makeGeometryResponse(id: string, empty = false): GeometryResponse {
  return {
    id,
    cad: {},
    walls: empty
      ? {}
      : {
          'A-WALL': {
            positions: new Float32Array([0, 0, 0, 1000, 0, 0, 1000, 3000, 0]),
            indices: new Uint32Array([0, 1, 2]),
            ranges: [{ id: 'w1', start: 0, count: 3 }],
          },
        },
    columns: {},
    bounds: { minX: 0, maxX: 1000, minZ: 0, maxZ: 1000 },
  };
}

function renderViewport() {
  return render(
    <QueryClientProvider client={createQueryClient()}>
      <ViewportCanvas />
    </QueryClientProvider>,
  );
}

describe('ViewportCanvas states, worker errors, and stale response handling', () => {
  const originalSendMessage = window.external.sendMessage;

  beforeEach(async () => {
    MockWorker.instances = [];
    vi.stubGlobal('Worker', MockWorker);
    useShellStore.setState({ locale: 'en', cameraMode: '3d' });
    await i18n.changeLanguage('en');
    useViewportStore.getState().clearPreviewState();
    useProjectImportStore.setState({
      files: [],
      outputPath: 'output/Reviteer_Model.rvt',
      jobStatus: 'idle',
      validatedInputKey: null,
      validationRevision: 0,
      importRevision: 0,
      error: null,
    });
  });

  afterEach(() => {
    window.external.sendMessage = originalSendMessage;
    vi.unstubAllGlobals();
    vi.restoreAllMocks();
  });

  it('shows distinct loading, ready, and empty states for native host responses', async () => {
    window.external.sendMessage = vi.fn();
    let resolvePreview!: (value: ViewportPreview | null) => void;
    vi.spyOn(photinoBridge, 'invoke').mockImplementation(
      () =>
        new Promise((resolve) => {
          resolvePreview = resolve as (value: ViewportPreview | null) => void;
        }),
    );

    renderViewport();
    expect(screen.getByTestId('viewport-state-loading')).toBeInTheDocument();

    await act(async () => {
      resolvePreview(null);
    });

    expect(await screen.findByTestId('viewport-state-empty')).toBeInTheDocument();
    expect(screen.queryByTestId('viewport-scene')).not.toBeInTheDocument();
  });

  it('renders an in-flow info header without a made-up scale and groups view toggles in one menu (FE-17, FE-18)', async () => {
    vi.spyOn(photinoBridge, 'invoke').mockResolvedValue(null);
    renderViewport();
    await screen.findByTestId('viewport-state-empty');

    expect(screen.queryByText(/1:50/)).not.toBeInTheDocument();
    const header = screen.getByText(/COORDS/).parentElement!.parentElement!;
    expect(header.className).not.toContain('absolute');

    for (const name of ['Grid', 'XREF', 'Labels']) {
      expect(screen.queryByRole('button', { name })).not.toBeInTheDocument();
    }
    fireEvent.keyDown(screen.getByRole('button', { name: 'View' }), { key: 'Enter' });
    expect(screen.getByRole('menuitemcheckbox', { name: 'Grid' })).toBeInTheDocument();
    expect(screen.getByRole('menuitemcheckbox', { name: 'XREF' })).toBeInTheDocument();
    expect(screen.getByRole('menuitemcheckbox', { name: 'Labels' })).toBeInTheDocument();
  });

  it('offers an Add drawing call to action in the empty viewer', async () => {
    vi.spyOn(photinoBridge, 'invoke').mockResolvedValue(null);
    useProjectImportStore.setState({ files: [] });
    renderViewport();
    const empty = await screen.findByTestId('viewport-state-empty');
    expect(empty.querySelector('button')).toHaveTextContent('Add drawing');
  });

  it('shows empty state when preview produces zero renderable geometry', async () => {
    renderViewport();
    await waitFor(() => expect(MockWorker.instances).toHaveLength(1));

    const worker = MockWorker.instances[0];
    await act(async () => {
      worker.emitResponse(makeGeometryResponse(worker.posted[0].id, true));
    });

    expect(await screen.findByTestId('viewport-state-empty')).toBeInTheDocument();
    expect(screen.getByText(/no renderable 2D or 3D geometry/i)).toBeInTheDocument();
  });

  it('shows query error state and retries via refetch', async () => {
    window.external.sendMessage = vi.fn();
    let previewCalls = 0;
    const invokeSpy = vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
      if (method === 'conversion.getPreview') {
        previewCalls += 1;
        if (previewCalls === 1) {
          throw new Error('Preview pipe disconnected');
        }
        return previewFixture;
      }
      if (method === 'profiles.list') {
        return [];
      }
      return undefined;
    });

    renderViewport();
    const errorPanel = await screen.findByTestId('viewport-state-error');
    expect(errorPanel).toHaveTextContent('Preview pipe disconnected');

    fireEvent.click(screen.getByRole('button', { name: 'Retry' }));
    await waitFor(() => expect(previewCalls).toBe(2));
    expect(invokeSpy).toHaveBeenCalledWith(
      'conversion.getPreview',
      { allowChunked: true, maxChunkBytes: PREVIEW_CHUNK_BYTES },
      PREVIEW_IPC_TIMEOUT_MS,
      expect.any(AbortSignal),
    );
    await waitFor(() => expect(MockWorker.instances).toHaveLength(1));

    const worker = MockWorker.instances[0];
    await act(async () => {
      worker.emitResponse(makeGeometryResponse(worker.posted[0].id));
    });

    expect(await screen.findByTestId('viewport-state-ready')).toBeInTheDocument();
    expect(screen.getByTestId('viewport-scene')).toBeInTheDocument();
  });

  it('handles worker errors and recovers when retrying worker build', async () => {
    renderViewport();
    await waitFor(() => expect(MockWorker.instances).toHaveLength(1));

    const firstWorker = MockWorker.instances[0];
    await act(async () => {
      firstWorker.emitResponse({ id: firstWorker.posted[0].id, error: 'Triangulation overflow' });
    });

    const errorPanel = await screen.findByTestId('viewport-state-error');
    expect(errorPanel).toHaveTextContent('Triangulation overflow');

    fireEvent.click(screen.getByRole('button', { name: 'Retry' }));
    await waitFor(() => expect(MockWorker.instances).toHaveLength(2));

    const secondWorker = MockWorker.instances[1];
    await act(async () => {
      secondWorker.emitError('Worker crashed');
    });
    expect(await screen.findByTestId('viewport-state-error')).toHaveTextContent('Worker crashed');

    fireEvent.click(screen.getByRole('button', { name: 'Retry' }));
    await waitFor(() => expect(MockWorker.instances).toHaveLength(3));

    const thirdWorker = MockWorker.instances[2];
    await act(async () => {
      thirdWorker.emitResponse(makeGeometryResponse(thirdWorker.posted[0].id));
    });

    expect(await screen.findByTestId('viewport-state-ready')).toBeInTheDocument();
    expect(screen.getByTestId('viewport-scene')).toHaveAttribute('data-geometry-id', thirdWorker.posted[0].id);
  });

  it('re-runs the worker instead of sticking on the spinner when a result arrives for a stale revision', async () => {
    renderViewport();
    await waitFor(() => expect(MockWorker.instances).toHaveLength(1));
    const first = MockWorker.instances[0];
    const firstId = first.posted[0].id;

    // Inputs change while the worker is busy, then the (now stale) result arrives.
    useProjectImportStore.setState({ importRevision: useProjectImportStore.getState().importRevision + 1 });
    await act(async () => {
      first.emitResponse(makeGeometryResponse(firstId));
    });

    await waitFor(() => expect(MockWorker.instances.length).toBeGreaterThan(1));
    const next = MockWorker.instances[MockWorker.instances.length - 1];
    await act(async () => {
      next.emitResponse(makeGeometryResponse(next.posted[0].id));
    });
    expect(await screen.findByTestId('viewport-state-ready')).toBeInTheDocument();
  });

  it('ignores stale worker responses from superseded preview requests', async () => {
    renderViewport();
    await waitFor(() => expect(MockWorker.instances).toHaveLength(1));

    const firstWorker = MockWorker.instances[0];
    const staleId = firstWorker.posted[0].id;

    // Trigger worker error then retry to spawn a second worker with a newer requestId
    await act(async () => {
      firstWorker.emitMessageError();
    });
    fireEvent.click(screen.getByRole('button', { name: 'Retry' }));
    await waitFor(() => expect(MockWorker.instances).toHaveLength(2));

    const secondWorker = MockWorker.instances[1];
    const currentId = secondWorker.posted[0].id;
    expect(currentId).not.toBe(staleId);

    // Emit a stale response carrying the old requestId on the active worker -> must be ignored
    await act(async () => {
      secondWorker.emitResponse(makeGeometryResponse(staleId));
    });
    expect(screen.getByTestId('viewport-state-loading')).toBeInTheDocument();
    expect(screen.queryByTestId('viewport-scene')).not.toBeInTheDocument();

    // Emit current requestId -> transitions to ready
    await act(async () => {
      secondWorker.emitResponse(makeGeometryResponse(currentId));
    });
    expect(await screen.findByTestId('viewport-state-ready')).toBeInTheDocument();
    expect(screen.getByTestId('viewport-scene')).toHaveAttribute('data-geometry-id', currentId);
  });

  it('renders localized Arabic state copy when locale is ar', async () => {
    useShellStore.setState({ locale: 'ar' });
    await i18n.changeLanguage('ar');
    window.external.sendMessage = vi.fn();
    vi.spyOn(photinoBridge, 'invoke').mockResolvedValue(null);

    renderViewport();
    expect(await screen.findByTestId('viewport-state-empty')).toHaveTextContent('لا توجد معاينة محمّلة');
  });

  it('supports localized progress, cancellation, and retry in loading state (EN & AR)', async () => {
    window.external.sendMessage = vi.fn();
    let chunkCallCount = 0;
    const invokeSpy = vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
      if (method === 'profiles.list') return DEFAULT_FIRM_PROFILES;
      if (method === 'conversion.getPreview') {
        chunkCallCount += 1;
        if (chunkCallCount === 1) {
          return {
            revision: 4,
            chunkIndex: 0,
            totalChunks: 2,
            totalChars: 20,
            chunkData: '{"a":1,',
            layers: ['A-WALL'],
            levelName: 'Level 1',
          };
        }
        return previewFixture;
      }
      if (method === 'conversion.getPreviewChunk') {
        return await new Promise(() => {}); // keep pending so user can cancel
      }
      return true;
    });

    renderViewport();
    expect(await screen.findByText('Downloading preview geometry (1 / 2)…')).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    expect(await screen.findByTestId('viewport-state-cancelled')).toHaveTextContent('Preview loading cancelled');
    expect(invokeSpy).toHaveBeenCalledWith('conversion.cancelPreview', { revision: null }, PREVIEW_IPC_TIMEOUT_MS);

    useShellStore.setState({ locale: 'ar' });
    await i18n.changeLanguage('ar');
    expect(screen.getByTestId('viewport-state-cancelled')).toHaveTextContent('تم إلغاء تحميل المعاينة');

    fireEvent.click(screen.getByRole('button', { name: 'إعادة المحاولة' }));
    await waitFor(() => expect(MockWorker.instances).toHaveLength(1));
    const worker = MockWorker.instances[0];
    await act(async () => {
      worker.emitResponse(makeGeometryResponse(worker.posted[0].id));
    });
    expect(await screen.findByTestId('viewport-state-ready')).toBeInTheDocument();
  });

  it('cancels pending preview and ignores late host or worker results when file is removed during preview', async () => {
    window.external.sendMessage = vi.fn();
    let resolveChunk!: (value: unknown) => void;

    useProjectImportStore.setState({
      files: [{
        id: 'drawing::1',
        name: 'Drawing-.dwg',
        path: 'C:/cad/Drawing-.dwg',
        sizeBytes: 1500,
        kind: 'dwg',
        role: 'primary',
        status: 'ready',
      }],
      jobStatus: 'validated',
      validatedInputKey: 'drawing-key',
      hostPreviewRevision: 5,
      validationRevision: 1,
      importRevision: 1,
    });
    const { getConversionInputKey, buildConversionRequest } = await import('@/features/project-import/api/projectImportIpc');
    const { DEFAULT_FIRM_PROFILES } = await import('@/features/project-import/api/presets');
    const req = buildConversionRequest(
      useProjectImportStore.getState().files,
      DEFAULT_FIRM_PROFILES,
      useProjectImportStore.getState().selectedProfileId,
      useProjectImportStore.getState().outputPath,
      useShellStore.getState().arabicCadNormalization,
    );
    const inputKey = getConversionInputKey(req);
    useProjectImportStore.setState({ validatedInputKey: inputKey });

    const invokeSpy = vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
      if (method === 'profiles.list') return DEFAULT_FIRM_PROFILES;
      if (method === 'conversion.getPreview') {
        return {
          revision: 5,
          chunkIndex: 0,
          totalChunks: 2,
          totalChars: 20,
          chunkData: '{"a":1,',
          layers: ['A-WALL'],
          levelName: 'Level 1',
        };
      }
      if (method === 'conversion.getPreviewChunk') {
        return await new Promise((resolve) => {
          resolveChunk = resolve;
        });
      }
      return true;
    });

    renderViewport();
    expect(await screen.findByText('Downloading preview geometry (1 / 2)…')).toBeInTheDocument();

    // Remove the file while chunk 2 is in-flight
    act(() => {
      useProjectImportStore.getState().removeFile('drawing::1');
    });

    expect(await screen.findByTestId('viewport-state-empty')).toBeInTheDocument();

    // Late chunk resolves from old revision -> must NOT restore preview or start worker
    await act(async () => {
      resolveChunk?.({
        revision: 5,
        chunkIndex: 1,
        totalChunks: 2,
        totalChars: 20,
        chunkData: '"b":2}',
      });
    });

    expect(screen.getByTestId('viewport-state-empty')).toBeInTheDocument();
    expect(MockWorker.instances).toHaveLength(0);
    expect(invokeSpy).toHaveBeenCalledWith('conversion.clearPreview', expect.anything(), 10_000);
  });

  it('terminates the worker and ignores late worker results when file is removed during worker build', async () => {
    window.external.sendMessage = vi.fn();
    useProjectImportStore.setState({
      files: [{
        id: 'drawing::1',
        name: 'Drawing-.dwg',
        path: 'C:/cad/Drawing-.dwg',
        sizeBytes: 1500,
        kind: 'dwg',
        role: 'primary',
        status: 'ready',
      }],
      jobStatus: 'validated',
      hostPreviewRevision: 2,
      validationRevision: 1,
      importRevision: 1,
    });
    const { getConversionInputKey, buildConversionRequest } = await import('@/features/project-import/api/projectImportIpc');
    const { DEFAULT_FIRM_PROFILES } = await import('@/features/project-import/api/presets');
    const req = buildConversionRequest(
      useProjectImportStore.getState().files,
      DEFAULT_FIRM_PROFILES,
      useProjectImportStore.getState().selectedProfileId,
      useProjectImportStore.getState().outputPath,
      useShellStore.getState().arabicCadNormalization,
    );
    useProjectImportStore.setState({ validatedInputKey: getConversionInputKey(req) });

    vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
      if (method === 'profiles.list') return DEFAULT_FIRM_PROFILES;
      if (method === 'conversion.getPreview') {
        return { ...previewFixture, revision: 2 };
      }
      return true;
    });

    renderViewport();
    await waitFor(() => expect(MockWorker.instances).toHaveLength(1));
    const worker = MockWorker.instances[0];
    expect(screen.getByTestId('viewport-state-loading')).toBeInTheDocument();

    act(() => {
      useProjectImportStore.getState().removeFile('drawing::1');
    });

    expect(await screen.findByTestId('viewport-state-empty')).toBeInTheDocument();
    expect(worker.terminated).toBe(true);

    // Late worker response must be ignored
    await act(async () => {
      worker.emitResponse(makeGeometryResponse(worker.posted[0].id));
    });
    expect(screen.getByTestId('viewport-state-empty')).toBeInTheDocument();
  });
});
