import '@/shared/i18n/i18n';
import i18n from '@/shared/i18n/i18n';
import { fireEvent, render, screen } from '@testing-library/react';
import { createRef } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { ConversionModeSelect } from '@/features/guided-conversion/components/ConversionModeSelect';
import { GuidedComposer } from '@/features/guided-conversion/components/GuidedComposer';
import { GuidedFooterActions } from '@/features/guided-conversion/components/GuidedFooterActions';
import { GuidedStatusAlert } from '@/features/guided-conversion/components/GuidedStatusAlert';
import { useConversionMode } from '@/features/guided-conversion/store/useConversionMode';
import { expectNamedControls } from '@/shared/testing/accessibleNames';

vi.mock('@/features/project-import/components/FirmProfileSection', () => ({ FirmProfileSection: () => null }));

const LOCALES = ['en', 'ar'] as const;

beforeEach(() => {
  useConversionMode.setState({ mode: 'simplified', language: null, draftNote: '' });
});
afterEach(async () => {
  await i18n.changeLanguage('en');
});

describe.each(LOCALES)('guided controls (%s)', (lng) => {
  const t = i18n.getFixedT(lng);

  beforeEach(async () => {
    await i18n.changeLanguage(lng);
  });

  describe('GuidedFooterActions', () => {
    it('shows restart only after the review started and calls onReset', () => {
      const onReset = vi.fn();
      const { rerender } = render(
        <GuidedFooterActions t={t} started={false} busy={false} onReset={onReset} />,
      );
      expect(screen.queryByRole('button', { name: t('guided.restart') })).not.toBeInTheDocument();

      rerender(
        <GuidedFooterActions t={t} started busy={false} onReset={onReset} />,
      );
      fireEvent.click(screen.getByRole('button', { name: t('guided.restart') }));
      expect(onReset).toHaveBeenCalledTimes(1);
      expectNamedControls();
    });

    it('never renders an Advanced hand-off control', () => {
      render(<GuidedFooterActions t={t} started busy={false} onReset={vi.fn()} />);
      expect(screen.queryByRole('button', { name: t('guided.advanced') })).not.toBeInTheDocument();
      expect(screen.queryByRole('button', { name: /Advanced|المتقدم/ })).not.toBeInTheDocument();
    });
  });

  describe('GuidedComposer', () => {
    function renderComposer(overrides: Partial<Parameters<typeof GuidedComposer>[0]> = {}) {
      const props = {
        t, note: '', onNote: vi.fn(), busy: false, canSend: true, blocker: null, localHelp: false,
        consentNeeded: false, aiChip: <span>AI chip</span>, settings: <p>settings body</p>,
        started: false, onSend: vi.fn(), ...overrides,
      };
      render(<GuidedComposer {...props} />);
      return props;
    }

    it('reports a blocker in a status region with its action', () => {
      const onBlockerAction = vi.fn();
      renderComposer({ blocker: 'addDrawing', onBlockerAction });
      const status = screen.getByRole('status');
      expect(status).toHaveTextContent(t('guided.blocker.addDrawing'));
      fireEvent.click(screen.getByRole('button', { name: t('guided.action.addDrawing') }));
      expect(onBlockerAction).toHaveBeenCalledWith('addDrawing');
    });

    it('forwards typing and submits through the send button', () => {
      const onNote = vi.fn();
      const onSend = vi.fn();
      renderComposer({ onNote, onSend });
      fireEvent.change(screen.getByLabelText(t('guided.note')), { target: { value: 'hello' } });
      expect(onNote).toHaveBeenCalledWith('hello');
      fireEvent.click(screen.getByRole('button', { name: t('guided.send') }));
      expect(onSend).toHaveBeenCalledTimes(1);
    });

    it('sends on Enter, keeps Shift+Enter for newlines, and ignores Enter while busy', () => {
      const onSend = vi.fn();
      const { unmount } = render(
        <GuidedComposer t={t} note="hi" onNote={vi.fn()} busy={false} canSend blocker={null} localHelp={false}
          consentNeeded={false} aiChip={<span>chip</span>} settings={<p>s</p>} started={false} onSend={onSend} />,
      );
      const box = screen.getByLabelText(t('guided.note'));
      fireEvent.keyDown(box, { key: 'Enter', shiftKey: true });
      expect(onSend).not.toHaveBeenCalled();
      fireEvent.keyDown(box, { key: 'Enter' });
      expect(onSend).toHaveBeenCalledTimes(1);
      unmount();
      const busySend = vi.fn();
      render(
        <GuidedComposer t={t} note="hi" onNote={vi.fn()} busy canSend blocker={null} localHelp={false}
          consentNeeded={false} aiChip={<span>chip</span>} settings={<p>s</p>} started={false} onSend={busySend} />,
      );
      fireEvent.keyDown(screen.getByLabelText(t('guided.note')), { key: 'Enter' });
      expect(busySend).not.toHaveBeenCalled();
    });

    it('disables send when the composer cannot send yet', () => {
      renderComposer({ canSend: false });
      expect(screen.getByRole('button', { name: t('guided.send') })).toBeDisabled();
    });

    it('keeps the note box and send once the review has started, as an instruction turn (REG-08)', () => {
      renderComposer({ started: true, note: 'Include the roof', canSend: true });
      expect(screen.getByLabelText(t('guided.note'))).toBeInTheDocument();
      expect(screen.getByRole('button', { name: t('guided.send') })).toBeEnabled();
      expect(screen.getByRole('button', { name: t('guided.settings') })).toBeInTheDocument();
    });

    it('keeps the settings gear named and exposes the chip', () => {
      renderComposer();
      fireEvent.click(screen.getByRole('button', { name: t('guided.settings') }));
      expect(screen.getByText('AI chip')).toBeInTheDocument();
      expectNamedControls();
    });
  });

  describe('GuidedStatusAlert', () => {
    const base = {
      t, snapshot: undefined, stale: false, showRecoveryCard: false, recoveryText: '', errorDetail: null,
      needsStatusRefresh: false, busy: false, connected: true, ready: true, isFetching: false,
      recoveryRef: createRef<HTMLDivElement>(), retryRef: createRef<HTMLButtonElement>(),
      onRecoveryAction: vi.fn(), onApprovePartial: vi.fn(), onCheckStatus: vi.fn(), onRetry: vi.fn(),
    };

    it('shows the stale message and no retry action by default', () => {
      render(<GuidedStatusAlert {...base} stale />);
      expect(screen.getByText(t('guided.stale'))).toBeInTheDocument();
      expect(screen.queryByRole('button', { name: t('guided.checkStatus') })).not.toBeInTheDocument();
    });

    it('calls onCheckStatus when the snapshot needs a refresh', () => {
      const onCheckStatus = vi.fn();
      render(<GuidedStatusAlert {...base} needsStatusRefresh onCheckStatus={onCheckStatus} />);
      fireEvent.click(screen.getByRole('button', { name: t('guided.checkStatus') }));
      expect(onCheckStatus).toHaveBeenCalledTimes(1);
    });

    it('toggles the error details and keeps the disclosure named', () => {
      render(<GuidedStatusAlert {...base} recoveryText="Something failed" errorDetail="HTTP 503" />);
      const toggle = screen.getByRole('button', { name: t('guided.errorDetails') });
      fireEvent.click(toggle);
      expect(screen.getByText('HTTP 503')).toBeInTheDocument();
      expect(screen.getByRole('button', { name: t('guided.hideErrorDetails') })).toBeInTheDocument();
      expectNamedControls();
    });

    it('offers a retry for a retryable snapshot only when connected and ready', () => {
      const snapshot = { retryable: true, budget: undefined } as never;
      const { rerender } = render(<GuidedStatusAlert {...base} snapshot={snapshot} connected={false} />);
      expect(screen.getByRole('button', { name: t('guided.retryReview') })).toBeDisabled();

      const onRetry = vi.fn();
      rerender(<GuidedStatusAlert {...base} snapshot={snapshot} onRetry={onRetry} />);
      fireEvent.click(screen.getByRole('button', { name: t('guided.retryReview') }));
      expect(onRetry).toHaveBeenCalledTimes(1);
    });
  });

  describe('ConversionModeSelect', () => {
    it('lists both modes as named tabs and switches the stored mode', () => {
      render(<ConversionModeSelect />);
      // Tab names include the one-line description, so match the label as a prefix.
      const advanced = screen.getByRole('tab', { name: new RegExp(`^${t('guided.advanced')}`) });
      expect(screen.getByRole('tab', { name: new RegExp(`^${t('guided.modeGuided')}`) }))
        .toHaveAttribute('aria-selected', 'true');
      fireEvent.mouseDown(advanced);
      fireEvent.click(advanced);
      expect(useConversionMode.getState().mode).toBe('advanced');
      expect(screen.getByRole('tablist', { name: t('guided.mode') })).toBeInTheDocument();
      expectNamedControls();
    });
  });
});
