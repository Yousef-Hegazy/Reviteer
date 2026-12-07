import '@/shared/i18n/i18n';
import i18n from '@/shared/i18n/i18n';
import { DirectionProvider } from '@radix-ui/react-direction';
import { QueryClientProvider } from '@tanstack/react-query';
import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { AdvancedClarifications } from '@/features/guided-conversion/components/AdvancedClarifications';
import { useGuidedSession } from '@/features/guided-conversion/api/useGuidedQuestions';
import { useConversionMode } from '@/features/guided-conversion/store/useConversionMode';
import { usePreflightStore } from '@/features/preflight-exceptions/store/usePreflightStore';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import { photinoBridge } from '@/shared/bridge/photinoBridge';
import { createQueryClient } from '@/shared/query/queryClient';
import { useShellStore } from '@/shared/stores/useShellStore';
import type { GuidedIntentSnapshot } from '@/shared/contracts/generated';

const questions = [
  {
    version: 1,
    id: 'question-verify',
    order: 1,
    dependencyIds: [],
    prompt: 'Confirm the floor-height evidence',
    options: [
      { id: 'verify', label: 'Verify from the section', action: 'Verify', effect: 'Unverified' },
      { id: 'defer', label: 'Defer to Advanced', action: 'Defer', effect: 'Unverified' },
      { id: 'accept', label: 'Use 3,600 mm', action: 'Resolve', effect: 'ChangeMapping' },
    ],
    recommendedOptionId: 'verify',
    rationale: 'The source drawing has a section note.',
    evidenceIds: ['section-1', 'level-2'],
    cardRevision: 2,
  },
  {
    version: 1,
    id: 'question-complete',
    order: 2,
    dependencyIds: [],
    prompt: 'Use the mapped wall type',
    options: [
      { id: 'accept', label: 'Use Generic - 200 mm', action: 'Resolve', effect: 'KeepExistingMapping' },
      { id: 'defer', label: 'Defer to Advanced', action: 'Defer', effect: 'Unverified' },
    ],
    recommendedOptionId: 'accept',
    rationale: 'The selected profile contains a matching wall type.',
    evidenceIds: ['A-WALL-EXT'],
    cardRevision: 1,
  },
] as const;

const snapshot = {
  version: 1,
  intentId: 'intent-handoff-queue',
  sequence: 4,
  previewRevision: 31,
  state: 'AdvancedRequired',
  reason: 'VerificationRequired',
  nextAction: 'ReviewInAdvanced',
  deliveryMode: 'AppManagedBatch',
  questions: [
    {
      question: questions[0],
      decisionId: 'decision-verify',
      cardRevision: 2,
      status: 'VerificationPending',
      chosenOptionId: 'verify',
    },
    {
      question: questions[1],
      decisionId: 'decision-complete',
      cardRevision: 1,
      status: 'Resolved',
      chosenOptionId: 'accept',
    },
  ],
  unresolvedDecisions: [
    {
      decisionId: 'decision-verify',
      questionId: 'question-verify',
      status: 'VerificationPending',
      reason: 'VerificationRequired',
    },
  ],
  current: true,
  hasNewerState: false,
  errorCode: 'None',
  retryable: false,
} as const;

function renderClarifications() {
  const client = createQueryClient();
  return render(
    <DirectionProvider dir="ltr">
      <QueryClientProvider client={client}>
        <AdvancedClarifications />
      </QueryClientProvider>
    </DirectionProvider>,
  );
}

describe('Advanced handoff queue', () => {
  beforeEach(async () => {
    await i18n.changeLanguage('en');
    useShellStore.setState({ locale: 'en' });
    useConversionMode.setState({ mode: 'advanced', language: 'en' });
    useProjectImportStore.setState({ validationRevision: 12, hostPreviewRevision: 31 });
    usePreflightStore.setState({ drawerOpen: false, activeTier: 'tier1', reasonFilter: 'all', searchQuery: '' });
    useGuidedSession.getState().setIntent({
      id: 'intent-handoff-queue',
      revision: 12,
      provider: { providerKind: 'PersonalDeepSeek', modelId: 'deepseek-chat' },
      complete: true,
    });
    vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
      if (method === 'ai.guidedQuestions') {
        return snapshot;
      }
      return true;
    });
  });

  afterEach(() => {
    useGuidedSession.setState({ intent: null, selections: {} });
    vi.restoreAllMocks();
  });

  it('keeps verification work actionable and collapses completed answers', async () => {
    usePreflightStore.setState({ activeTier: 'tier3', reasonFilter: 'UNMAPPED_LAYER', searchQuery: 'stale' });
    renderClarifications();

    const review = await screen.findByRole('button', { name: /Review decision: Confirm the floor-height evidence/i });
    expect(review).toBeEnabled();
    expect(screen.getAllByText('section-1')).toHaveLength(1);
    const savedVerification = screen.getByRole('button', { name: /Verify from the section/ });
    expect(savedVerification).toHaveAttribute('aria-pressed', 'true');
    expect(savedVerification).toHaveAttribute('aria-disabled', 'true');

    const history = screen.getByRole('button', { name: 'Completed history (1)' });
    expect(history).toHaveAttribute('aria-expanded', 'false');
    expect(screen.queryByText('Use the mapped wall type')).not.toBeInTheDocument();

    fireEvent.click(review);
    expect(usePreflightStore.getState().activeTier).toBe('tier1');
    expect(usePreflightStore.getState().reasonFilter).toBe('all');
    expect(usePreflightStore.getState().searchQuery).toBe('section-1');
    expect(usePreflightStore.getState().drawerOpen).toBe(true);

    fireEvent.click(history);
    await waitFor(() => expect(screen.getByText('Use the mapped wall type')).toBeInTheDocument());
  });

  it('keeps the Arabic handoff queue right-to-left and isolates evidence identifiers', async () => {
    await act(async () => {
      await i18n.changeLanguage('ar');
      useShellStore.setState({ locale: 'ar' });
      useConversionMode.setState({ mode: 'advanced', language: 'ar' });
    });

    renderClarifications();

    const queue = await screen.findByRole('group', { name: /قرارات تحتاج إلى مراجعة/ });
    expect(queue.closest('section')).toHaveAttribute('dir', 'rtl');
    const review = screen.getByRole('button', { name: /مراجعة القرار/ });
    expect(review).toBeEnabled();
    expect(review.querySelector('bdi')?.textContent).toBe('Confirm the floor-height evidence');
    expect(review.querySelector('bdi')).toHaveAttribute('dir', 'auto');
    expect(screen.getAllByText('section-1').every((node) => node.tagName.toLowerCase() === 'bdi')).toBe(true);
  });

  it('answers an open handoff decision with its authoritative card revision', async () => {
    const openSnapshot = {
      ...snapshot,
      questions: [
        { ...snapshot.questions[0], status: 'Open', chosenOptionId: null },
        snapshot.questions[1],
      ],
      unresolvedDecisions: [
        { ...snapshot.unresolvedDecisions[0], status: 'Open' },
      ],
    } as const;
    const invoke = vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (_method, payload) => {
      if ((payload as { operation?: string }).operation === 'snapshot') return openSnapshot;
      if ((payload as { operation?: string }).operation === 'answer') {
        return { accepted: true, duplicate: false, operationId: 'answer-1', snapshot: openSnapshot, rejectionReason: 'None' };
      }
      return true;
    });

    renderClarifications();
    fireEvent.click(await screen.findByRole('button', { name: /Use 3,600 mm/ }));

    await waitFor(() => expect(invoke).toHaveBeenCalledWith('ai.guidedQuestions', expect.objectContaining({
      operation: 'answer',
      intentId: 'intent-handoff-queue',
      questionId: 'question-verify',
      cardRevision: 2,
      optionId: 'accept',
      operationId: expect.any(String),
      sharingApproved: false,
    })));
  });

  it.each(['Completed', 'Failed', 'Cancelled'] as const)(
    'keeps 0, 1, and 5 question handoffs stable after %s',
    async (state) => {
      for (const count of [0, 1, 5]) {
        const records = Array.from({ length: count }, (_, index) => ({
          question: {
            ...snapshot.questions[0].question,
            id: `terminal-${state}-${index + 1}`,
            order: index + 1,
            prompt: `Terminal ${state} decision ${index + 1}`,
            evidenceIds: [`evidence-${index + 1}`],
          },
          decisionId: `terminal-decision-${index + 1}`,
          cardRevision: index + 2,
          status: 'Open' as const,
          isAssumption: false,
          chosenOptionId: null,
        }));
        const terminalSnapshot: GuidedIntentSnapshot = {
          ...snapshot,
          sequence: 10 + count,
          state,
          questions: records,
          unresolvedDecisions: records.map((record) => ({
            decisionId: record.decisionId,
            questionId: record.question.id,
            status: 'Open',
            reason: 'QuestionsAvailable',
          })),
        };
        vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
          if (method === 'ai.guidedQuestions') return terminalSnapshot;
          return true;
        });

        const rendered = renderClarifications();
        if (count === 0) {
          await waitFor(() => expect(screen.queryByRole('group')).not.toBeInTheDocument());
        } else {
          const queue = await screen.findByRole('group', { name: `Needs review (${count})` });
          expect(queue.querySelectorAll('button')).toHaveLength(count);
        }
        rendered.unmount();
        vi.restoreAllMocks();
      }
    },
  );
});
