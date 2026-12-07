import type { TFunction } from 'i18next';
import { useState } from 'react';
import type { GuidedQuestionRecord } from '@/shared/contracts/generated';
import { QuestionCard } from '@/features/guided-conversion/components/QuestionCard';
import { Badge } from '@/shared/ui/badge';
import { Button } from '@/shared/ui/button';

interface AnsweredQuestionHistoryProps {
  records: readonly GuidedQuestionRecord[];
  t: TFunction;
  /** Re-sends an answer, or answers a failed one differently. Absent in read-only transcripts. */
  onAnswer?: (questionId: string, optionId: string) => void;
  onAnswerText?: (questionId: string, text: string) => void;
  disabled?: boolean;
}

/** Visible transcript: each answered question is an assistant bubble followed by the user's chosen answer. */
export function AnsweredQuestionHistory({ records, t, onAnswer, onAnswerText, disabled = false }: AnsweredQuestionHistoryProps) {
  const [differently, setDifferently] = useState<string | null>(null);
  if (records.length === 0) return null;

  return (
    <section aria-label={t('guided.answeredQuestions', { count: records.length })}>
      <ol className="space-y-2">
        {records.map((record) => {
          const option = record.question.options.find((item) => item.id === record.chosenOptionId);
          const failed = Boolean(record.applyFailure) && record.status === 'LocalReviewRequired';
          const answerLabel = option?.label ?? record.answerText ?? '';
          return (
            <li key={record.decisionId} className="space-y-1.5">
              <div className="max-w-[92%] rounded-2xl rounded-ss-sm border border-border bg-card p-3 text-sm">
                <h4 className="font-medium"><bdi>{record.question.prompt}</bdi></h4>
              </div>
              {answerLabel && (
                <div className="ms-auto w-fit max-w-[85%] rounded-2xl rounded-se-sm bg-primary px-3 py-2 text-sm text-primary-foreground">
                  <bdi>{answerLabel}</bdi>
                  {record.isAssumption && <Badge variant="secondary" className="ms-2">{t('guided.assumption')}</Badge>}
                </div>
              )}
              {failed && (
                <div role="alert" className="max-w-[92%] space-y-2 rounded-md border border-status-amber-border bg-status-amber-bg p-3 text-sm text-status-amber">
                  <p>{t(`guided.applyFailed.${record.applyFailure}`, { defaultValue: t('guided.applyFailed.generic') })}</p>
                  {onAnswer && (
                    <div className="flex flex-wrap gap-2">
                      {record.chosenOptionId && (
                        <Button type="button" size="xs" variant="outline" disabled={disabled}
                          onClick={() => onAnswer(record.question.id, record.chosenOptionId!)}>
                          {t('guided.applyFailed.retry')}
                        </Button>
                      )}
                      <Button type="button" size="xs" variant="outline" disabled={disabled}
                        onClick={() => setDifferently(record.question.id)}>
                        {t('guided.applyFailed.differently')}
                      </Button>
                    </div>
                  )}
                </div>
              )}
              {failed && onAnswer && differently === record.question.id && (
                <QuestionCard question={record.question} disabled={disabled} t={t}
                  onSelect={() => undefined}
                  onSubmit={(optionId) => { setDifferently(null); onAnswer(record.question.id, optionId); }}
                  onSubmitText={onAnswerText && ((text) => { setDifferently(null); onAnswerText(record.question.id, text); })} />
              )}
            </li>
          );
        })}
      </ol>
    </section>
  );
}
