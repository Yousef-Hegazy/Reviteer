import type { TFunction } from 'i18next';
import type { GuidedQuestionRecord } from '@/shared/contracts/generated';
import {
  Accordion, AccordionContent, AccordionItem, AccordionTrigger,
} from '@/shared/ui/accordion';

interface AnsweredQuestionHistoryProps {
  records: readonly GuidedQuestionRecord[];
  t: TFunction;
}

export function AnsweredQuestionHistory({ records, t }: AnsweredQuestionHistoryProps) {
  if (records.length === 0) return null;

  return (
    <Accordion type="single" collapsible className="rounded-md border border-border px-3">
      <AccordionItem value="answered-questions" className="border-b-0">
        <AccordionTrigger className="py-3 text-start">
          {t('guided.answeredQuestions', { count: records.length })}
        </AccordionTrigger>
        <AccordionContent>
          <ol className="space-y-2">
            {records.map((record) => {
              const option = record.question.options.find((item) => item.id === record.chosenOptionId);
              return (
                <li key={record.decisionId} className="rounded-md border border-border bg-card p-3 text-sm">
                  <h4 className="font-medium"><bdi>{record.question.prompt}</bdi></h4>
                  {option && <p className="mt-1 text-muted-foreground"><bdi>{option.label}</bdi></p>}
                </li>
              );
            })}
          </ol>
        </AccordionContent>
      </AccordionItem>
    </Accordion>
  );
}
