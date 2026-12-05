import '@/shared/i18n/i18n';
import i18n from '@/shared/i18n/i18n';
import { DirectionProvider } from '@radix-ui/react-direction';
import { QueryClientProvider } from '@tanstack/react-query';
import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { AdvancedClarifications } from '@/features/guided-conversion/components/AdvancedClarifications';
import { useGuidedSession } from '@/features/guided-conversion/api/useGuidedQuestions';
import { useConversionMode } from '@/features/guided-conversion/store/useConversionMode';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import { photinoBridge } from '@/shared/bridge/photinoBridge';
import { createQueryClient } from '@/shared/query/queryClient';
import { useShellStore } from '@/shared/stores/useShellStore';

const questions = [
  {
    version: 1,
    id: 'question-verify',
    order: 1,
    dependencyIds: [],
    prompt: 'Confirm the floor-height evidence',
    options: [
      { id: 'verify', label: 'Verify from the section' },
      { id: 'defer', label: 'Defer to Advanced' },
      { id: 'accept', label: 'Use 3,600 mm' },
    ],
    recommendedOptionId: 'verify',
    rationale: 'The source drawing has a section note.',
    evidenceIds: ['section-1', 'level-2'],
  },
  {
    version: 1,
    id: 'question-complete',
    order: 2,
    dependencyIds: [],
    prompt: 'Use the mapped wall type',
    options: [
      { id: 'accept', label: 'Use Generic - 200 mm' },
      { id: 'defer', label: 'Defer to Advanced' },
    ],
    recommendedOptionId: 'accept',
    rationale: 'The selected profile contains a matching wall type.',
    evidenceIds: ['A-WALL-EXT'],
  },
];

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
    useProjectImportStore.setState({ validationRevision: 12 });
    useGuidedSession.getState().setIntent({
      id: 'intent-handoff-queue',
      revision: 12,
      provider: { providerKind: 'PersonalDeepSeek', modelId: 'deepseek-chat' },
      complete: true,
      advanced: true,
    });
    vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
      if (method === 'ai.guidedQuestions') {
        return { current: true, questions, answers: { 'question-verify': 'verify', 'question-complete': 'accept' } };
      }
      return true;
    });
  });

  afterEach(() => {
    useGuidedSession.setState({ intent: null, selections: {} });
    vi.restoreAllMocks();
  });

  it('keeps verification work actionable and collapses completed answers', async () => {
    renderClarifications();

    const review = await screen.findByRole('button', { name: /Review decision: Confirm the floor-height evidence/i });
    expect(review).toBeEnabled();
    expect(screen.getAllByText('section-1')).toHaveLength(2);
    const savedVerification = screen.getByRole('radio', { name: /Verify from the section/ });
    expect(savedVerification).toBeChecked();
    expect(savedVerification).toBeDisabled();

    const history = screen.getByRole('button', { name: 'Completed history (1)' });
    expect(history).toHaveAttribute('aria-expanded', 'false');
    expect(screen.queryByText('Use the mapped wall type')).not.toBeInTheDocument();

    fireEvent.click(review);
    expect(document.getElementById('advanced-question-question-verify')).toHaveFocus();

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
    expect(screen.getByRole('button', { name: /مراجعة القرار/ })).toBeEnabled();
    expect(screen.getAllByText('section-1').every((node) => node.getAttribute('dir') === 'auto')).toBe(true);
  });
});
