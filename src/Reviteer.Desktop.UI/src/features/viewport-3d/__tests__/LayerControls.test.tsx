import '@/shared/i18n/i18n';
import { QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { LayerControls } from '@/features/viewport-3d/components/LayerControls';
import { useViewportStore } from '@/features/viewport-3d/store/useViewportStore';
import { createQueryClient } from '@/shared/query/queryClient';

const modelState = vi.hoisted(() => ({ data: undefined as unknown }));

vi.mock('@/features/viewport-3d/api/useViewportModelQuery', () => ({
  useViewportModelQuery: () => ({ data: modelState.data }),
}));

function renderLayers() {
  return render(
    <QueryClientProvider client={createQueryClient()}>
      <LayerControls />
    </QueryClientProvider>,
  );
}

function modelWithLayers(layerNames: string[]) {
  return {
    layers: layerNames,
    rawCadGraph: { layers: layerNames.map((name) => ({ name })), entities: [] },
    semanticModel: { walls: [], columns: [] },
  };
}

describe('LayerControls (FE-19, FE-20)', () => {
  beforeEach(() => {
    modelState.data = undefined;
    useViewportStore.setState({ hiddenLayers: [], focusedLayer: null });
  });

  afterEach(() => {
    modelState.data = undefined;
  });

  it('shows an empty state and no hardcoded layer names when the drawing has no layers', () => {
    modelState.data = modelWithLayers([]);
    renderLayers();

    expect(screen.getByText('No layers in this drawing yet.')).toBeInTheDocument();
    for (const fake of ['A-OPENING', 'A-ROOM', 'S-COLUMN', 'A-SLAB']) {
      expect(screen.queryByText(fake)).toBeNull();
    }
  });

  it('lists only the layers that the drawing actually contains', () => {
    modelState.data = modelWithLayers(['A-WALL']);
    renderLayers();

    expect(screen.getByText('A-WALL')).toBeInTheDocument();
    expect(screen.queryByText('A-ROOM')).toBeNull();
    expect(screen.queryByText('No layers in this drawing yet.')).toBeNull();
  });

  it('highlights a layer when its checkbox receives keyboard focus', () => {
    modelState.data = modelWithLayers(['A-WALL']);
    renderLayers();

    const checkbox = screen.getByRole('checkbox', { name: 'A-WALL' });
    fireEvent.focusIn(checkbox);
    expect(useViewportStore.getState().focusedLayer).toBe('A-WALL');

    fireEvent.focusOut(checkbox);
    expect(useViewportStore.getState().focusedLayer).toBeNull();
  });
});
