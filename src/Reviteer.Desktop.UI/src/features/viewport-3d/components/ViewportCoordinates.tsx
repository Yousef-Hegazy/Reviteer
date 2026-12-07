import { useEffect, useRef } from 'react';
import { useTranslation } from 'react-i18next';
import { useViewportStore } from '@/features/viewport-3d/store/useViewportStore';

function formatCoords(c: { x: number; y: number; z: number }) {
  return `X: ${c.x.toFixed(0)} Y: ${c.y.toFixed(0)} Z: ${c.z.toFixed(0)}`;
}

/** Coordinates are written straight to the DOM; pointer moves never re-render React. */
export function Coordinates() {
  const { t } = useTranslation();
  const valueRef = useRef<HTMLSpanElement>(null);
  useEffect(() => {
    const write = (c: { x: number; y: number; z: number }) => {
      if (valueRef.current) valueRef.current.textContent = formatCoords(c);
    };
    write(useViewportStore.getState().coords);
    return useViewportStore.subscribe((state, prev) => {
      if (state.coords !== prev.coords) write(state.coords);
    });
  }, []);
  return (
    <span className="font-mono tabular-nums" dir="ltr">
      {t('viewport.coords')} <span ref={valueRef} data-testid="viewport-coords">{formatCoords({ x: 0, y: 0, z: 0 })}</span>
    </span>
  );
}
