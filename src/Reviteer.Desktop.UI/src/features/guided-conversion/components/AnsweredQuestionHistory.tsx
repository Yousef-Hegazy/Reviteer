import type { TFunction } from 'i18next';
import type { GuidedQuestionRecord } from '@/shared/contracts/generated';

interface AnsweredQuestionHistoryProps {
  records: readonly GuidedQuestionRecord[];
  t: TFunction;
}

/** Visible transcript: each answered question is an assistant bubble followed by the user's chosen answer. */
export function AnsweredQuestionHistory({ records, t }: AnsweredQuestionHistoryProps) {
  if (records.length === 0) return null;

  return (
    <section aria-label={t('guided.answeredQuestions', { count: records.length })}>
      <ol className="space-y-2">
        {records.map((record) => {
          const option = record.question.options.find((item) => item.id === record.chosenOptionId);
          return (
            <li key={record.decisionId} className="space-y-1.5">
              <div className="max-w-[92%] rounded-2xl rounded-ss-sm border border-border bg-card p-3 text-sm">
                <h4 className="font-medium"><bdi>{record.question.prompt}</bdi></h4>
              </div>
              {option && (
                <div className="ms-auto w-fit max-w-[85%] rounded-2xl rounded-se-sm bg-primary px-3 py-2 text-sm text-primary-foreground">
                  <bdi>{option.label}</bdi>
                </div>
              )}
            </li>
          );
        })}
      </ol>
    </section>
  );
}
