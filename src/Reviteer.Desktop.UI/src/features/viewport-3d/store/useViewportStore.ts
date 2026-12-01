import { create } from 'zustand';

export type Highlight = 'green' | 'amber' | 'red';
export interface ViewportBounds { minX: number; maxX: number; minZ: number; maxZ: number }
interface ViewportState {
  hiddenLayers: string[]; grid: boolean; xref: boolean; labels: boolean; selected: string | null; hovered: string | null;
  focusedLayer: string | null; focusLayer: (layer: string | null) => void;
  focusedRegionId: string | null;
  focusBounds: ViewportBounds | null;
  focusVersion: number;
  focusRegion: (region: { id: string; boundsMm: { minX: number; maxX: number; minY: number; maxY: number } } | null) => void;
  ambiguousLayers: string[]; setAmbiguousLayers: (layers: string[]) => void;
  highlights: Record<string, Highlight>; fitVersion: number; zoom: number; coords: {x: number; y: number; z: number};
  previewProgress: { loaded: number; total: number } | null;
  previewCancelled: boolean;
  setPreviewProgress: (progress: { loaded: number; total: number } | null) => void;
  setPreviewCancelled: (cancelled: boolean) => void;
  toggleLayer: (layer: string) => void; toggleGrid: () => void; toggleXref: () => void; toggleLabels: () => void;
  select: (id: string | null) => void; hover: (id: string | null) => void;
  setHighlight: (id: string, value: Highlight) => void; fit: () => void; setZoom: (zoom: number) => void;
  setHighlights: (values: Record<string, Highlight>) => void;
  replaceHighlights: (values: Record<string, Highlight>) => void;
  clearPreviewState: () => void;
  setCoords: (x: number, y: number, z: number) => void;
}

export const useViewportStore = create<ViewportState>(set => ({
  hiddenLayers: [], grid: true, xref: true, labels: true, selected: null, hovered: null, focusedLayer: null,
  focusedRegionId: null, focusBounds: null, focusVersion: 0, ambiguousLayers: [],
  focusLayer: focusedLayer => set({focusedLayer}),
  focusRegion: region => set(s => region
    ? {
        focusedRegionId: region.id,
        focusBounds: {
          minX: region.boundsMm.minX,
          maxX: region.boundsMm.maxX,
          minZ: region.boundsMm.minY,
          maxZ: region.boundsMm.maxY,
        },
        focusVersion: s.focusVersion + 1,
        zoom: 100,
      }
    : { focusedRegionId: null, focusBounds: null, focusVersion: s.focusVersion + 1, zoom: 100 }),
  setAmbiguousLayers: ambiguousLayers => set({ambiguousLayers}),
  highlights: {}, fitVersion: 0, zoom: 100, coords: {x: 0, y: 0, z: 0},
  previewProgress: null,
  previewCancelled: false,
  setPreviewProgress: previewProgress => set({previewProgress}),
  setPreviewCancelled: previewCancelled => set({previewCancelled}),
  toggleLayer: layer => set(s => ({hiddenLayers: s.hiddenLayers.includes(layer) ? s.hiddenLayers.filter(x => x !== layer) : [...s.hiddenLayers, layer]})),
  toggleGrid: () => set(s => ({grid: !s.grid})),
  toggleXref: () => set(s => ({xref: !s.xref})),
  toggleLabels: () => set(s => ({labels: !s.labels})),
  select: selected => set({selected}),
  hover: hovered => set({hovered}),
  setHighlight: (id, value) => set(s => ({highlights: {...s.highlights, [id]: value}})),
  setHighlights: values => set(s => ({highlights: {...s.highlights, ...values}})),
  replaceHighlights: values => set({highlights: values}),
  clearPreviewState: () => set({
    hiddenLayers: [], selected: null, hovered: null, focusedLayer: null,
    focusedRegionId: null, focusBounds: null, ambiguousLayers: [], highlights: {},
    previewProgress: null, previewCancelled: false,
  }),
  fit: () => set(s => ({fitVersion: s.fitVersion + 1, focusedRegionId: null, focusBounds: null, zoom: 100})),
  setZoom: zoom => set({zoom: Math.max(25, Math.min(400, zoom))}),
  setCoords: (x, y, z) => set({coords: {x, y, z}}),
}));
