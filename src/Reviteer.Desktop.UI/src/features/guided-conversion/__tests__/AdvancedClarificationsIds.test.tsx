import '@/shared/i18n/i18n';
import { fireEvent, render, screen } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { AdvancedClarifications } from '@/features/guided-conversion/components/AdvancedClarifications';

const handoff = vi.hoisted(() => ({ data: undefined as unknown }));

vi.mock('@/features/project-import/api/useAdvancedHandoffSnapshot', () => ({
  useAdvancedHandoffSnapshot: () => ({
    snapshot: { data: handoff.data },
    answer: { isPending: false, isError: false, data: undefined, mutate: vi.fn() },
  }),
}));

vi.mock('@/features/guided-conversion/api/useGuidedQuestions', () => ({
  useGuidedSession: (selector: (state: unknown) => unknown) =>
    selector({ intent: { id: 'intent-1' }, selections: {}, select: vi.fn() }),
}));

vi.mock('@/features/guided-conversion/components/QuestionCard', () => ({
  QuestionCard: ({ question }: { question: { prompt: string } }) => <div>{question.prompt}</div>,
}));

function record(decisionId: string, questionId: string, status: 'Open' | 'Resolved') {
  return {
    decisionId,
    status,
    cardRevision: 1,
    chosenOptionId: null,
    question: { id: questionId, prompt: `Prompt ${questionId}`, order: 1, evidenceIds: [], options: [] },
  };
}

describe('AdvancedClarifications element ids (FE-35)', () => {
  it('never renders duplicate ids when the same question is in both lists', () => {
    // Same question appears as unresolved (open decision) and completed (resolved record).
    handoff.data = {
      current: true,
      previewRevision: 1,
      questions: [record('d1', 'q1', 'Resolved'), record('d2', 'q2', 'Open')],
      unresolvedDecisions: [{ decisionId: 'd1' }, { decisionId: 'd2' }],
    };
    const { container } = render(<AdvancedClarifications />);

    fireEvent.click(screen.getByRole('button', { name: /Completed history/i }));

    const ids = Array.from(container.querySelectorAll('[id]'))
      .map((el) => el.id)
      .filter((id) => id.startsWith('advanced-'));
    expect(new Set(ids).size).toBe(ids.length);
    expect(ids).toContain('advanced-unresolved-q2');
    expect(ids).toContain('advanced-completed-q1');
  });
});
