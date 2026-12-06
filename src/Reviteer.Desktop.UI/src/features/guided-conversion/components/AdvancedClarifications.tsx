import { ChevronDown, ChevronRight } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { useGuidedSession } from '@/features/guided-conversion/api/useGuidedQuestions';
import { QuestionCard } from '@/features/guided-conversion/components/QuestionCard';
import { useConversionMode } from '@/features/guided-conversion/store/useConversionMode';
import { useAdvancedHandoffSnapshot } from '@/features/project-import/api/useAdvancedHandoffSnapshot';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import { usePreflightStore } from '@/features/preflight-exceptions/store/usePreflightStore';
import { Button } from '@/shared/ui/button';
import { Collapsible, CollapsibleContent, CollapsibleTrigger } from '@/shared/ui/collapsible';
import { getLocaleDirection, useShellStore } from '@/shared/stores/useShellStore';

// Separate id prefixes per list so the same question in both lists never yields duplicate DOM ids.
const unresolvedElementId = (questionId: string) => `advanced-unresolved-${questionId}`;
const completedElementId = (questionId: string) => `advanced-completed-${questionId}`;

export function AdvancedClarifications() {
  const { i18n } = useTranslation();
  const uiLanguage = useShellStore((s) => s.locale);
  const language = useConversionMode((s) => s.language) ?? uiLanguage;
  const previewRevision = useProjectImportStore((s) => s.hostPreviewRevision);
  const intent = useGuidedSession((s) => s.intent);
  const selections = useGuidedSession((s) => s.selections);
  const select = useGuidedSession((s) => s.select);
  const { snapshot, answer } = useAdvancedHandoffSnapshot(intent?.id ?? null);
  const handoff = snapshot.data;
  const records = handoff?.questions ?? [];
  if (!records.length) return null;
  const t = i18n.getFixedT(language);
  const unresolvedDecisionIds = new Set((handoff?.unresolvedDecisions ?? []).map((decision) => decision.decisionId));
  const orderedRecords = [...records].sort((left, right) => left.question.order - right.question.order);
  const unresolved = orderedRecords.filter((record) => unresolvedDecisionIds.has(record.decisionId));
  const completed = orderedRecords.filter((record) => record.status === 'Resolved');
  const currentPreview = Boolean(handoff?.current && handoff.previewRevision === previewRevision);
  const isArabic = language.startsWith('ar');
  const reviewDecisionLabel = t('guided.reviewDecision', {
    defaultValue: isArabic ? 'مراجعة القرار:' : 'Review decision:',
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
              {unresolved.map((record) => (
              <li key={record.decisionId}>
                <Button
                  type="button"
                  variant="outline"
                  className="h-auto w-full justify-start gap-2 whitespace-normal px-2.5 py-2 text-start"
                  onClick={() => {
                    if (record.status !== 'Open') {
                      const preflight = usePreflightStore.getState();
                      preflight.setActiveTier('tier1');
                      preflight.setReasonFilter('all');
                      preflight.setSearchQuery(record.question.evidenceIds[0] ?? '');
                      preflight.setDrawerOpen(true);
                      return;
                    }
                    const target = document.getElementById(unresolvedElementId(record.question.id));
                    target?.scrollIntoView?.({ block: 'center' });
                    target?.focus();
                  }}
                >
                  <span className="min-w-0 flex-1 space-y-0.5">
                    <span className="block break-words text-xs">
                      <span>{reviewDecisionLabel} </span><bdi dir="auto">{record.question.prompt}</bdi>
                    </span>
                    {record.question.evidenceIds.length > 0 && (
                      <span className="block break-words text-[11px] text-muted-foreground">
                        {record.question.evidenceIds.map((evidence, index) => (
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
      {unresolved.map((record) => (
        <div
          key={record.decisionId}
          id={unresolvedElementId(record.question.id)}
          tabIndex={-1}
          className="rounded-md outline-none focus-visible:ring-2 focus-visible:ring-ring"
        >
          <QuestionCard question={record.question} selected={selections[record.question.id]} answer={record.chosenOptionId ?? undefined}
            disabled={!currentPreview || answer.isPending || record.status !== 'Open'} t={t}
            onSelect={(optionId) => select(record.question.id, optionId)}
            onSubmit={(optionId) => answer.mutate({
              questionId: record.question.id,
              cardRevision: record.cardRevision,
              optionId,
            })} />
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
            {completed.map((record) => (
              <div key={record.decisionId} id={completedElementId(record.question.id)}>
                <QuestionCard question={record.question} selected={selections[record.question.id]} answer={record.chosenOptionId ?? undefined}
                  disabled t={t} onSelect={() => undefined} onSubmit={() => undefined} />
              </div>
            ))}
          </CollapsibleContent>
        </Collapsible>
      )}
      {(answer.isError || answer.data?.accepted === false) && <p role="alert" className="text-sm text-status-red">{t('guided.failed')}</p>}
    </section>
  );
}
