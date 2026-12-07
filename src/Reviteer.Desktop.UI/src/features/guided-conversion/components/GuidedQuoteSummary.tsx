import type { TFunction } from 'i18next';
import type { GuidedIntentSnapshot } from '@/shared/contracts/generated';
import type { LocaleCode } from '@/shared/stores/useShellStore';

interface GuidedQuoteSummaryProps {
  t: TFunction;
  language: LocaleCode;
  budget: GuidedIntentSnapshot['budget'];
  providerKind: string;
}

export function GuidedQuoteSummary({ t, language, budget, providerKind }: GuidedQuoteSummaryProps) {
  return (
    <>
    {budget?.status === 'Admitted' && budget.estimatedMicroUsd != null && budget.remainingJobs != null ? (
      <dl aria-label={t('guided.managedQuote')} className="space-y-1 rounded-md border border-border bg-card p-3 text-sm">
        <div className="flex justify-between gap-2">
          <dt>{t('guided.estimate')}</dt>
          <dd><bdi>{new Intl.NumberFormat(language, {
            style: 'currency', currency: 'USD', maximumFractionDigits: 6,
          }).format(budget.estimatedMicroUsd / 1_000_000)}</bdi></dd>
        </div>
        <div className="flex justify-between gap-2">
          <dt>{t('guided.allowance')}</dt>
          <dd><bdi>{new Intl.NumberFormat(language).format(budget.remainingJobs)}</bdi></dd>
        </div>
      </dl>
    ) : providerKind !== 'ManagedDeepSeek' ? (
      <p className="text-sm text-muted-foreground">{t('guided.personalQuota')}</p>
    ) : null}
    </>
  );
}
