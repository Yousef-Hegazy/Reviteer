import { fireEvent, render, screen } from '@testing-library/react';
import { beforeEach, expect, it, vi } from 'vitest';
import i18n from '@/shared/i18n/i18n';
import { QuestionCard } from '@/features/guided-conversion/components/QuestionCard';
import { AnsweredQuestionHistory } from '@/features/guided-conversion/components/AnsweredQuestionHistory';
import { useViewportStore } from '@/features/viewport-3d/store/useViewportStore';
import { makeQuestion, makeRecord } from '@/features/guided-conversion/__tests__/guidedTestFixtures';

beforeEach(async () => {
  await i18n.changeLanguage('en');
  useViewportStore.getState().select(null);
});

function renderCard(props: Partial<Parameters<typeof QuestionCard>[0]> = {}) {
  const onSelect = vi.fn();
  const onSubmit = vi.fn();
  render(<QuestionCard question={makeQuestion(1)} disabled={false} t={i18n.getFixedT('en')}
    onSelect={onSelect} onSubmit={onSubmit} {...props} />);
  return { onSelect, onSubmit };
}

it('answers with a single chip click and has no Submit button (FE-05)', () => {
  const { onSelect, onSubmit } = renderCard();
  expect(screen.queryByRole('button', { name: /submit/i })).not.toBeInTheDocument();
  fireEvent.click(screen.getByRole('button', { name: /^Defer/ }));
  expect(onSelect).toHaveBeenCalledWith('defer');
  expect(onSubmit).toHaveBeenCalledWith('defer');
});

it('does not answer when disabled and explains why (FE-05)', () => {
  const { onSubmit } = renderCard({ disabled: true });
  fireEvent.click(screen.getByRole('button', { name: /^Defer/ }));
  expect(onSubmit).not.toHaveBeenCalled();
  expect(screen.getByRole('note')).toHaveTextContent(/unavailable until/i);
});

it('explains every option, not only the recommended one (FE-06)', () => {
  renderCard();
  expect(screen.getByText('Confirm the CAD evidence before applying this mapping.')).toBeInTheDocument();
  expect(screen.getByText('Postpones this and continues without it.')).toBeInTheDocument();
});

it('discloses why it is asked and highlights evidence in the viewer (FE-06)', () => {
  renderCard();
  expect(screen.queryByText('Matches the inspected evidence.')).not.toBeInTheDocument();
  fireEvent.click(screen.getByRole('button', { name: 'Why am I asked?' }));
  expect(screen.getByText('Matches the inspected evidence.')).toBeInTheDocument();
  fireEvent.click(screen.getByRole('button', { name: 'Show A-WALL in the viewer' }));
  expect(useViewportStore.getState().selected).toBe('A-WALL');
});

it('shows answered questions as assistant and user bubbles (FE-04)', () => {
  const record = makeRecord(makeQuestion(1), 'Resolved', 'verify');
  render(<AnsweredQuestionHistory records={[record]} t={i18n.getFixedT('en')} />);
  expect(screen.getByRole('region', { name: /Answered questions/ })).toBeInTheDocument();
  expect(screen.getByText('Question 1?')).toBeInTheDocument();
  expect(screen.getByText('Verify')).toBeInTheDocument();
});

it('uses Start over wording with a reason instead of contradicting restart copy (FE-03)', () => {
  expect(i18n.t('guided.restart')).toBe('Start over');
  expect(i18n.t('guided.stale')).toMatch(/Start over/);
  expect(i18n.t('guided.stale')).not.toMatch(/Restart/);
  expect(i18n.t('guided.restartHint')).toMatch(/different AI/);
});
