import { type KeyboardEvent, type PointerEvent, type ReactNode, useRef } from 'react';
import { cn } from '@/shared/ui/cn';

interface ResizablePaneProps {
  /** Which edge of the workspace the pane is docked to (logical, flips in RTL). */
  side: 'start' | 'end';
  width: number;
  min: number;
  max: number;
  label: string;
  rtl: boolean;
  onWidthChange: (width: number) => void;
  children: ReactNode;
  className?: string;
}

const KEY_STEP = 16;

/** Pane with a keyboard- and pointer-operable splitter on its inner edge. */
export function ResizablePane({
  side,
  width,
  min,
  max,
  label,
  rtl,
  onWidthChange,
  children,
  className,
}: ResizablePaneProps) {
  const drag = useRef<{ x: number; width: number } | null>(null);
  // Positive screen-space dx grows a start pane in LTR; every flip inverts it.
  const sign = (side === 'start' ? 1 : -1) * (rtl ? -1 : 1);

  const onPointerDown = (event: PointerEvent<HTMLDivElement>) => {
    drag.current = { x: event.clientX, width };
    event.currentTarget.setPointerCapture?.(event.pointerId);
  };
  const onPointerMove = (event: PointerEvent<HTMLDivElement>) => {
    if (!drag.current) return;
    onWidthChange(drag.current.width + sign * (event.clientX - drag.current.x));
  };
  const onPointerUp = () => {
    drag.current = null;
  };
  const onKeyDown = (event: KeyboardEvent<HTMLDivElement>) => {
    const screenDir = event.key === 'ArrowRight' ? 1 : event.key === 'ArrowLeft' ? -1 : 0;
    if (screenDir === 0) return;
    event.preventDefault();
    onWidthChange(width + sign * screenDir * KEY_STEP);
  };

  return (
    <div className={cn('relative flex min-h-0 shrink-0', className)} style={{ width }}>
      {children}
      <div
        role="separator"
        tabIndex={0}
        aria-orientation="vertical"
        aria-label={label}
        aria-valuemin={min}
        aria-valuemax={max}
        aria-valuenow={width}
        onPointerDown={onPointerDown}
        onPointerMove={onPointerMove}
        onPointerUp={onPointerUp}
        onPointerCancel={onPointerUp}
        onKeyDown={onKeyDown}
        className={cn(
          'absolute inset-y-0 z-10 w-1.5 cursor-col-resize touch-none bg-transparent transition-colors hover:bg-primary/30 focus-visible:bg-primary/40 focus-visible:outline-none',
          side === 'start' ? '-end-0.5' : '-start-0.5',
        )}
      />
    </div>
  );
}
