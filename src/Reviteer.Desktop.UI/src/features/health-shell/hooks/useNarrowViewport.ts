import { useSyncExternalStore } from 'react';

export const NARROW_BREAKPOINT_PX = 1100;
const QUERY = `(max-width: ${NARROW_BREAKPOINT_PX - 1}px)`;

function subscribe(callback: () => void) {
  if (typeof window === 'undefined' || !window.matchMedia) return () => undefined;
  const mql = window.matchMedia(QUERY);
  mql.addEventListener('change', callback);
  return () => mql.removeEventListener('change', callback);
}

const getSnapshot = () =>
  typeof window !== 'undefined' && !!window.matchMedia && window.matchMedia(QUERY).matches;

/** True below ~1100 px, where side panes become overlays instead of squeezing the viewer. */
export function useNarrowViewport(): boolean {
  return useSyncExternalStore(subscribe, getSnapshot, () => false);
}
