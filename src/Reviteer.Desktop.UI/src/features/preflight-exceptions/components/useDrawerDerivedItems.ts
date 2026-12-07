import { useEffect, useMemo } from 'react';
import { BUILDING_SUGGESTION_CATEGORIES } from '@/features/preflight-exceptions/api/usePreflightExceptions';
import type {
  ExceptionFilter,
  PreflightDiagnosticsSnapshot,
  PreflightExceptionItem,
} from '@/features/preflight-exceptions/types';
import { useViewportStore } from '@/features/viewport-3d/store/useViewportStore';

/** Mirrors the diagnostics snapshot into the 3D viewport highlight/ambiguous-layer state. */
export function useViewportHighlightSync(
  data: PreflightDiagnosticsSnapshot | undefined,
  hasFiles: boolean,
  validationRevision: number,
): void {
  useEffect(() => {
    const viewport = useViewportStore.getState();
    if (!hasFiles && validationRevision > 0) {
      viewport.replaceHighlights({});
      viewport.setAmbiguousLayers([]);
      return;
    }
    if (!data) return;
    const nextHighlights: Record<string, 'green' | 'amber' | 'red'> = {};
    const nextAmbiguous = new Set<string>();
    for (const item of data.items) {
      const prev = nextHighlights[item.elementId];
      if (item.severity === 'red' || (item.severity === 'amber' && prev !== 'red') || !prev) {
        nextHighlights[item.elementId] = item.severity;
      }
      if (
        item.severity !== 'green' &&
        item.suggestedCategory !== 'Ignore' &&
        (!BUILDING_SUGGESTION_CATEGORIES.has(item.suggestedCategory) || item.reasonCode === 'AMBIGUOUS_MAPPING')
      ) {
        nextAmbiguous.add(item.cadLayer);
      }
    }
    viewport.replaceHighlights(nextHighlights);
    viewport.setAmbiguousLayers(Array.from(nextAmbiguous));
  }, [data, hasFiles, validationRevision]);
}

/** Pure derivations (suggestions, ignore summary, counts, filtering, grouping) over the diagnostics items. */
export function useDrawerDerivedItems(
  items: readonly PreflightExceptionItem[],
  searchQuery: string,
  reasonFilter: ExceptionFilter,
  selectedId: string | null,
) {
  const suggestedBuildingItems = useMemo(() => {
    const seen = new Set<string>();
    const result: PreflightExceptionItem[] = [];
    for (const item of items) {
      if (item.severity === 'green') continue;
      if (!BUILDING_SUGGESTION_CATEGORIES.has(item.suggestedCategory)) continue;
      const key = item.cadLayer.toLowerCase();
      if (seen.has(key)) continue;
      seen.add(key);
      result.push(item);
    }
    return result;
  }, [items]);

  const nonBuildingIgnoreSummary = useMemo(() => {
    const layers = new Map<string, string>();
    const elementIds = new Set<string>();
    for (const item of items) {
      if (item.severity !== 'green' && item.suggestedCategory === 'Ignore') {
        const key = item.cadLayer.toLowerCase();
        if (!layers.has(key)) layers.set(key, item.cadLayer);
        elementIds.add(item.elementId);
      }
    }
    return { layers: Array.from(layers.values()), layerCount: layers.size, elementCount: elementIds.size };
  }, [items]);

  const countsByFilter = useMemo(() => {
    const counts: Record<ExceptionFilter, number> = {
      all: items.length,
      UNMAPPED_LAYER: 0,
      FALLBACK_FAMILY: 0,
      AMBIGUOUS_MAPPING: 0,
      DEVIATION: 0,
    };
    for (const item of items) {
      if (item.reasonCode !== 'READY') counts[item.reasonCode] += 1;
    }
    return counts;
  }, [items]);

  const filteredItems = useMemo(() => {
    const query = searchQuery.trim().toLowerCase();
    return items.filter((item) => {
      if (reasonFilter !== 'all' && item.reasonCode !== reasonFilter) return false;
      if (!query) return true;
      return (
        item.elementId.toLowerCase().includes(query) ||
        item.cadLayer.toLowerCase().includes(query) ||
        item.suggestedFamily.toLowerCase().includes(query)
      );
    });
  }, [items, reasonFilter, searchQuery]);

  const groups = useMemo(() => {
    const grouped = new Map<string, PreflightExceptionItem[]>();
    for (const item of filteredItems) {
      if (item.severity === 'green') continue;
      const key = item.cadLayer.toLowerCase();
      const group = grouped.get(key) ?? [];
      group.push(item);
      grouped.set(key, group);
    }
    return Array.from(grouped.values());
  }, [filteredItems]);

  const selectedItem = useMemo(
    () => items.find((item) => item.elementId === selectedId) ?? filteredItems[0] ?? items[0] ?? null,
    [items, filteredItems, selectedId],
  );

  const layerMatchCount = useMemo(() => {
    if (!selectedItem) return 0;
    return items.filter(
      (item) => item.cadLayer.toLowerCase() === selectedItem.cadLayer.toLowerCase() && item.severity !== 'green',
    ).length;
  }, [items, selectedItem]);

  return {
    suggestedBuildingItems,
    nonBuildingIgnoreSummary,
    countsByFilter,
    filteredItems,
    groups,
    selectedItem,
    layerMatchCount,
  };
}
