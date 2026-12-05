import { useTranslation } from 'react-i18next';
import { useGuidedQuestions, useGuidedSession } from '@/features/guided-conversion/api/useGuidedQuestions';
import { QuestionCard } from '@/features/guided-conversion/components/QuestionCard';
import { useConversionMode } from '@/features/guided-conversion/store/useConversionMode';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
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
  const next = questions.find((question) => !answers?.[question.id]);

  return (
    <section className="space-y-2" lang={language} dir={getLocaleDirection(language)} aria-label={t('guided.clarifications')}>
      <h3 className="text-sm font-medium">{t('guided.clarifications')}</h3>
      {questions.map((question) => (
        <QuestionCard key={question.id} question={question} selected={selections[question.id]} answer={answers?.[question.id]}
          disabled={answer.isPending || next?.id !== question.id} t={t}
          onSelect={(optionId) => select(question.id, optionId)}
          onSubmit={(optionId) => answer.mutate({ questionId: question.id, optionId })} />
      ))}
      {answer.isError && <p role="alert" className="text-sm text-status-red">{t('guided.failed')}</p>}
    </section>
  );
}
