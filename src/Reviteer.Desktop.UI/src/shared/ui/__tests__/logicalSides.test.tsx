import '@/shared/i18n/i18n';
import { DirectionProvider } from '@radix-ui/react-direction';
import { render, screen } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { type LogicalSide, resolvePhysicalSide, type TextDirection } from '@/shared/ui/logicalSide';
import { Sheet, SheetContent, SheetTitle } from '@/shared/ui/sheet';

const sources = import.meta.glob('/src/shared/ui/*.tsx', {
  query: '?raw',
  import: 'default',
  eager: true,
}) as Record<string, string>;

function renderSheet(dir: TextDirection, side?: LogicalSide) {
  return render(
    <DirectionProvider dir={dir}>
      <Sheet open>
        <SheetContent dir={dir} side={side}>
          <SheetTitle>Panel</SheetTitle>
        </SheetContent>
      </Sheet>
    </DirectionProvider>,
  );
}

describe('logical side resolution', () => {
  it('maps start and end to the physical edge for each direction', () => {
    expect(resolvePhysicalSide('end', 'ltr')).toBe('right');
    expect(resolvePhysicalSide('end', 'rtl')).toBe('left');
    expect(resolvePhysicalSide('start', 'ltr')).toBe('left');
    expect(resolvePhysicalSide('start', 'rtl')).toBe('right');
  });

  it('leaves physical and vertical sides unchanged', () => {
    expect(resolvePhysicalSide('top', 'rtl')).toBe('top');
    expect(resolvePhysicalSide('left', 'ltr')).toBe('left');
  });
});

describe('sheet placement follows the document direction', () => {
  it('opens the default sheet on the right in LTR and on the left in RTL', () => {
    const ltr = renderSheet('ltr');
    expect(screen.getByRole('dialog')).toHaveClass('right-0');
    ltr.unmount();

    renderSheet('rtl');
    expect(screen.getByRole('dialog')).toHaveClass('left-0');
  });

  it('treats an explicit start side as the reading-start edge', () => {
    renderSheet('rtl', 'start');
    expect(screen.getByRole('dialog')).toHaveClass('right-0');
  });
});

describe('menu, select and accordion primitives use logical spacing', () => {
  it.each(['select.tsx', 'dropdown-menu.tsx', 'accordion.tsx'])('%s has no physical left/right utilities', (file) => {
    const source = sources[`/src/shared/ui/${file}`];
    expect(source, file).toBeDefined();
    // Radix side-based animation classes stay physical because Radix reports physical sides.
    const offenders = source
      .split('\n')
      .filter((line) => !line.includes('data-[side='))
      .filter((line) => /(?<![\w-])(pl|pr|ml|mr|left|right)-(\d|\[|auto)|text-(left|right)\b/.test(line));
    expect(offenders).toEqual([]);
  });
});
