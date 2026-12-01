import '@/shared/i18n/i18n';
import { useState } from 'react';
import { DirectionProvider } from '@radix-ui/react-direction';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { beforeEach, describe, expect, it } from 'vitest';
import { getLocaleDirection, type LocaleCode, useShellStore } from '@/shared/stores/useShellStore';
import { Button } from '@/shared/ui/button';
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from '@/shared/ui/dialog';
import {
  Sheet,
  SheetContent,
  SheetDescription,
  SheetHeader,
  SheetTitle,
} from '@/shared/ui/sheet';

function TestOverlayHarness({
  kind,
  side = 'right',
}: {
  kind: 'sheet' | 'dialog';
  side?: 'left' | 'right';
}) {
  const [open, setOpen] = useState(false);
  const locale = useShellStore((s) => s.locale);
  const dir = getLocaleDirection(locale);

  return (
    <DirectionProvider dir={dir}>
      <div dir={dir}>
        <Button type="button" onClick={() => setOpen(true)}>
          Open Overlay
        </Button>

        {kind === 'sheet' ? (
          <Sheet open={open} onOpenChange={setOpen}>
            <SheetContent side={side}>
              <SheetHeader>
                <SheetTitle>Very Long Sheet Title That Should Wrap Without Overlapping Close Control</SheetTitle>
                <SheetDescription>Sheet header subtitle</SheetDescription>
              </SheetHeader>
            </SheetContent>
          </Sheet>
        ) : (
          <Dialog open={open} onOpenChange={setOpen}>
            <DialogContent>
              <DialogHeader>
                <DialogTitle>Very Long Dialog Title That Should Wrap Without Overlapping Close Control</DialogTitle>
                <DialogDescription>Dialog header subtitle</DialogDescription>
              </DialogHeader>
              <DialogFooter showCloseButton />
            </DialogContent>
          </Dialog>
        )}
      </div>
    </DirectionProvider>
  );
}

describe('Sheet and Dialog directional spacing, close label, keyboard close, and focus return', () => {
  beforeEach(() => {
    localStorage.clear();
    useShellStore.getState().setLocale('en');
  });

  it.each<{ locale: LocaleCode; expectedDir: 'ltr' | 'rtl'; expectedClose: string }>([
    { locale: 'en', expectedDir: 'ltr', expectedClose: 'Close' },
    { locale: 'ar', expectedDir: 'rtl', expectedClose: 'إغلاق' },
  ])('renders Sheet with logical header spacing, localized close ($locale), Escape close, and focus return', async ({
    locale,
    expectedDir,
    expectedClose,
  }) => {
    useShellStore.getState().setLocale(locale);
    render(<TestOverlayHarness kind="sheet" side={locale === 'ar' ? 'left' : 'right'} />);

    const trigger = screen.getByRole('button', { name: 'Open Overlay' });
    trigger.focus();
    fireEvent.click(trigger);

    const sheet = await screen.findByRole('dialog');
    expect(sheet.className).toContain(locale === 'ar' ? 'left-0' : 'right-0');
    if (expectedDir === 'rtl') {
      expect(sheet).toHaveAttribute('dir', 'rtl');
    }

    const header = sheet.querySelector('[data-slot="sheet-header"]');
    expect(header?.className).toContain('pe-12');
    expect(header?.className).toContain('text-start');

    const closeBtn = screen.getByRole('button', { name: expectedClose });
    expect(closeBtn.className).toContain('end-4');
    expect(closeBtn.className).not.toContain('right-4');

    fireEvent.keyDown(sheet, { key: 'Escape' });
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    await waitFor(() => expect(trigger).toHaveFocus());
  });

  it.each<{ locale: LocaleCode; expectedDir: 'ltr' | 'rtl'; expectedClose: string }>([
    { locale: 'en', expectedDir: 'ltr', expectedClose: 'Close' },
    { locale: 'ar', expectedDir: 'rtl', expectedClose: 'إغلاق' },
  ])('renders Dialog with logical header spacing, localized close ($locale), Escape close, and focus return', async ({
    locale,
    expectedDir,
    expectedClose,
  }) => {
    useShellStore.getState().setLocale(locale);
    render(<TestOverlayHarness kind="dialog" />);

    const trigger = screen.getByRole('button', { name: 'Open Overlay' });
    trigger.focus();
    fireEvent.click(trigger);

    const dialog = await screen.findByRole('dialog');
    if (expectedDir === 'rtl') {
      expect(dialog).toHaveAttribute('dir', 'rtl');
    }

    const header = dialog.querySelector('[data-slot="dialog-header"]');
    expect(header?.className).toContain('pe-6');
    expect(header?.className).toContain('text-start');
    expect(header?.className).not.toContain('sm:text-left');

    const title = dialog.querySelector('[data-slot="dialog-title"]');
    expect(title?.className).toContain('leading-snug');
    expect(title?.className).toContain('break-words');

    const closeButtons = screen.getAllByRole('button', { name: expectedClose });
    expect(closeButtons).toHaveLength(2);
    const iconCloseBtn = dialog.querySelector('[data-slot="dialog-close"]');
    expect(iconCloseBtn?.className).toContain('end-4');
    expect(iconCloseBtn?.className).not.toContain('right-4');

    fireEvent.keyDown(dialog, { key: 'Escape' });
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    await waitFor(() => expect(trigger).toHaveFocus());
  });
});
