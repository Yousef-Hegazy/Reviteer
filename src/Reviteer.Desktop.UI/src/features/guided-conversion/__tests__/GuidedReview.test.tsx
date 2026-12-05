import '@/shared/i18n/i18n';
import i18n from '@/shared/i18n/i18n';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { useEffect } from 'react';
import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import { useGuidedSession, type GuidedProvider } from '@/features/guided-conversion/api/useGuidedQuestions';
import { GuidedReview } from '@/features/guided-conversion/components/GuidedReview';
import { photinoBridge } from '@/shared/bridge/photinoBridge';

vi.mock('@/features/guided-conversion/components/GuidedProviderFields', () => ({
  GuidedProviderFields: ({ onSelection }: { onSelection: (provider: GuidedProvider) => void }) => {
    useEffect(() => {
      onSelection({ providerKind: 'ManagedDeepSeek', modelId: 'deepseek-chat' });
    }, [onSelection]);
    return null;
  },
}));

const budget = { estimatedMicroUsd: 1500, remainingJobs: 2 };

function renderReview(connected: boolean, prepare: () => Promise<number | null>) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <GuidedReview t={i18n.getFixedT('en')} language="en" connected={connected}
        revision={4} ready={false} canPrepare preparing={false} hasDrawing
        prepare={prepare} onReview={vi.fn()} />
    </QueryClientProvider>,
  );
}

beforeEach(() => useGuidedSession.getState().setIntent(null));
afterEach(() => vi.restoreAllMocks());

it('uses Send to begin preparation, with AI permission and an estimate before dispatch', async () => {
  const prepare = vi.fn().mockResolvedValue(4);
  const invoke = vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (_method, payload) =>
    (payload as { operation?: string }).operation === 'snapshot'
      ? { current: true, questions: [], answers: {} }
      : { ok: true, budget });
  renderReview(true, prepare);

  fireEvent.change(screen.getByRole('textbox'), { target: { value: 'Use the ground floor.' } });
  fireEvent.click(screen.getByRole('button', { name: 'Send' }));
  expect(screen.getByRole('dialog')).toBeInTheDocument();
  expect(invoke).not.toHaveBeenCalled();
  fireEvent.click(screen.getByRole('button', { name: 'Allow AI review' }));

  await screen.findByText('Conversion estimate');
  expect(prepare).toHaveBeenCalledTimes(1);
  expect(invoke).toHaveBeenCalledWith('ai.guidedQuestions',
    expect.objectContaining({ operation: 'prepare', sharingApproved: true }), 120_000);
  expect(invoke).not.toHaveBeenCalledWith('ai.guidedQuestions', expect.objectContaining({ operation: 'run' }), 120_000);
});

it('uses Send for local preparation while Revit is disconnected', async () => {
  const prepare = vi.fn().mockResolvedValue(4);
  const invoke = vi.spyOn(photinoBridge, 'invoke');
  renderReview(false, prepare);
  fireEvent.click(screen.getByRole('button', { name: 'Send' }));
  await waitFor(() => expect(prepare).toHaveBeenCalledTimes(1));
  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  expect(invoke).not.toHaveBeenCalled();
});
