import { ChevronDown, ChevronRight } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { useGuidedQuestions, useGuidedSession } from '@/features/guided-conversion/api/useGuidedQuestions';
import { QuestionCard } from '@/features/guided-conversion/components/QuestionCard';
import { useConversionMode } from '@/features/guided-conversion/store/useConversionMode';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import { Button } from '@/shared/ui/button';
import { Collapsible, CollapsibleContent, CollapsibleTrigger } from '@/shared/ui/collapsible';
import { getLocaleDirection, useShellStore } from '@/shared/stores/useShellStore';

export function AdvancedClarifications() {
  const { i18n } = useTranslation();
  const uiLanguage = useShellStore((s) => s.locale);
  const language = useConversionMode((s) => s.language) ?? uiLanguage;
  const revision = useProjectImportStore((s) => s.validationRevision);
  const intent = useGuidedSession((s) => s.intent);
  const selections = useGuidedSession((s) => s.selections);
  const select = useGuidedSession((s) => s.select);
  const { snapshot, answer } = useGuidedQuestions(intent?.revision === revision ? intent : null);
  const { questions, answers } = snapshot.data ?? {};
  if (!questions?.length) return null;
  const t = i18n.getFixedT(language);
  const orderedQuestions = [...questions].sort((left, right) => left.order - right.order);
  const isUnresolved = (questionId: string) => {
    const savedAnswer = answers?.[questionId];
    return !savedAnswer || savedAnswer === 'verify' || savedAnswer === 'defer';
  };
  const unresolved = orderedQuestions.filter((question) => isUnresolved(question.id));
  const completed = orderedQuestions.filter((question) => !isUnresolved(question.id));
  const next = orderedQuestions.find((question) => !answers?.[question.id]);
  const isArabic = language.startsWith('ar');
  const reviewLabel = (prompt: string) => t('guided.reviewDecision', {
    prompt,
    defaultValue: isArabic ? `مراجعة القرار: ${prompt}` : `Review decision: ${prompt}`,
  });

  return (
    <section className="space-y-2" lang={language} dir={getLocaleDirection(language)} aria-label={t('guided.clarifications')}>
      <h3 className="text-sm font-medium">{t('guided.clarifications')}</h3>
      {unresolved.length > 0 && (
        <div role="group" className="space-y-2" aria-label={t('guided.pendingDecisions', {
          count: unresolved.length,
          defaultValue: isArabic ? `قرارات تحتاج إلى مراجعة (${unresolved.length})` : `Needs review (${unresolved.length})`,
        })}>
          <h4 className="text-xs font-semibold text-status-amber">
            {t('guided.pendingDecisions', {
              count: unresolved.length,
              defaultValue: isArabic ? `قرارات تحتاج إلى مراجعة (${unresolved.length})` : `Needs review (${unresolved.length})`,
            })}
          </h4>
          <ul className="space-y-1.5">
            {unresolved.map((question) => (
              <li key={question.id}>
                <Button
                  type="button"
                  variant="outline"
                  className="h-auto w-full justify-start gap-2 whitespace-normal px-2.5 py-2 text-start"
                  onClick={() => {
                    const target = document.getElementById(`advanced-question-${question.id}`);
                    target?.scrollIntoView?.({ block: 'center' });
                    target?.focus();
                  }}
                >
                  <span className="min-w-0 flex-1 space-y-0.5">
                    <span className="block break-words text-xs"><bdi dir="auto">{reviewLabel(question.prompt)}</bdi></span>
                    {question.evidenceIds.length > 0 && (
                      <span className="block break-words text-[11px] text-muted-foreground">
                        {question.evidenceIds.map((evidence, index) => (
                          <span key={evidence}>
                            {index > 0 ? ' · ' : ''}<bdi dir="auto">{evidence}</bdi>
                          </span>
                        ))}
                      </span>
                    )}
                  </span>
                  <ChevronRight className="size-3.5 shrink-0 rtl:rotate-180" aria-hidden="true" />
                </Button>
              </li>
            ))}
          </ul>
        </div>
      )}
      {unresolved.map((question) => (
        <div
          key={question.id}
          id={`advanced-question-${question.id}`}
          tabIndex={-1}
          className="rounded-md outline-none focus-visible:ring-2 focus-visible:ring-ring"
        >
          <QuestionCard question={question} selected={selections[question.id]} answer={answers?.[question.id]}
            disabled={answer.isPending || next?.id !== question.id} t={t}
            onSelect={(optionId) => select(question.id, optionId)}
            onSubmit={(optionId) => answer.mutate({ questionId: question.id, optionId })} />
        </div>
      ))}
      {completed.length > 0 && (
        <Collapsible defaultOpen={false} className="rounded-md border border-border">
          <CollapsibleTrigger asChild>
            <Button type="button" variant="ghost" className="group h-auto w-full justify-start px-2.5 py-2 text-start text-xs">
              <span className="min-w-0 flex-1">
                {t('guided.completedHistory', {
                  count: completed.length,
                  defaultValue: isArabic ? `السجل المكتمل (${completed.length})` : `Completed history (${completed.length})`,
                })}
              </span>
              <ChevronDown className="size-3.5 shrink-0 group-data-[state=open]:rotate-180" aria-hidden="true" />
            </Button>
          </CollapsibleTrigger>
          <CollapsibleContent className="space-y-2 border-t border-border p-2">
            {completed.map((question) => (
              <div key={question.id} id={`advanced-question-${question.id}`}>
                <QuestionCard question={question} selected={selections[question.id]} answer={answers?.[question.id]}
                  disabled t={t} onSelect={() => undefined} onSubmit={() => undefined} />
              </div>
            ))}
          </CollapsibleContent>
        </Collapsible>
      )}
      {answer.isError && <p role="alert" className="text-sm text-status-red">{t('guided.failed')}</p>}
    </section>
  );
}
