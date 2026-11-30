import { create } from 'zustand';
export type Highlight = 'green' | 'amber' | 'red';
interface ViewportState {
  hiddenLayers: string[]; grid: boolean; xref: boolean; selected: string | null; hovered: string | null;
  highlights: Record<string, Highlight>; fitVersion: number; zoom: number; coords: {x: number; y: number; z: number};
  toggleLayer: (name: string) => void; toggleGrid: () => void; toggleXref: () => void;
  select: (id: string | null) => void; hover: (id: string | null) => void;
  setCoords: (x: number, y: number, z: number) => void;
  focusedLayer: string | null; focusLayer: (layer: string | null) => void;
  setHighlight: (id: string, value: Highlight) => void; fit: () => void; setZoom: (zoom: number) => void;
  setHighlights: (values: Record<string, Highlight>) => void;
  clearPreviewState: () => void;
}
export const useViewportStore = create<ViewportState>((set) => ({
  hiddenLayers: [], grid: true, xref: true, selected: null, hovered: null, focusedLayer: null, focusLayer: focusedLayer => set({focusedLayer}), highlights: {}, fitVersion: 0, zoom: 100, coords: {x: 0, y: 0, z: 0},
  toggleLayer: name => set(s => ({ hiddenLayers: s.hiddenLayers.includes(name) ? s.hiddenLayers.filter(n => n !== name) : [...s.hiddenLayers, name] })),
  toggleGrid: () => set(s => ({grid: !s.grid})), toggleXref: () => set(s => ({xref: !s.xref})),
  select: selected => set({selected}), hover: hovered => set({hovered}),
  setCoords: (x, y, z) => set({coords: {x, y, z}}),
  setHighlight: (id, value) => set(s => ({highlights: {...s.highlights, [id]: value}})),
  setHighlights: values => set(s => ({highlights: {...s.highlights, ...values}})),
  clearPreviewState: () => set({ hiddenLayers: [], selected: null, hovered: null, focusedLayer: null, highlights: {} }),
  fit: () => set(s => ({fitVersion: s.fitVersion + 1, zoom: 100})), setZoom: zoom => set({zoom: Math.max(25, Math.min(400, zoom))}),
}));
