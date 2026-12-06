import type { TFunction } from 'i18next';
import type { GuidedBuildPlanSummary as BuildPlan } from '@/shared/contracts/generated';

interface GuidedBuildPlanSummaryProps {
  plan: BuildPlan;
  t: TFunction;
}

function mappingLabelKey(source: BuildPlan['mappingSource']) {
  switch (source) {
    case 'ExistingProfileRules': return 'guided.mappingFromProfile';
    case 'ReviewedLocalOverrides': return 'guided.mappingFromOverrides';
    case 'ExistingProfileRulesAndReviewedOverrides': return 'guided.mappingFromBoth';
    default: return 'guided.mappingUnknown';
  }
}

export function GuidedBuildPlanSummary({ plan, t }: GuidedBuildPlanSummaryProps) {
  return (
    <section aria-labelledby="guided-build-plan-title" className="space-y-2 rounded-md border border-border bg-card p-3 text-sm">
      <div>
        <h3 id="guided-build-plan-title" className="font-semibold">{t('guided.buildPlanTitle')}</h3>
        <p className="text-xs text-muted-foreground">
          {t('guided.previewRevision', { revision: plan.previewRevision })}
        </p>
      </div>
      <dl className="grid grid-cols-2 gap-x-3 gap-y-1.5">
        <dt className="text-muted-foreground">{t('guided.buildableElements')}</dt>
        <dd className="text-end font-medium tabular-nums">{plan.buildableGeometryCount}</dd>
        <dt className="text-muted-foreground">{t('guided.excludedElements')}</dt>
        <dd className="text-end tabular-nums">{plan.excludedElementCount}</dd>
        <dt className="text-muted-foreground">{t('guided.defaultedItems')}</dt>
        <dd className="text-end tabular-nums">{plan.defaultedItemCount}</dd>
        <dt className="text-muted-foreground">{t('guided.unresolvedItems')}</dt>
        <dd className="text-end tabular-nums">{plan.unresolvedItemCount}</dd>
        <dt className="text-muted-foreground">{t('guided.profileMappings')}</dt>
        <dd className="text-end tabular-nums">{plan.verifiedProfileMappingCount}</dd>
        <dt className="text-muted-foreground">{t('guided.overrideMappings')}</dt>
        <dd className="text-end tabular-nums">{plan.verifiedOverrideMappingCount}</dd>
      </dl>
      <p className="text-xs text-muted-foreground">{t(mappingLabelKey(plan.mappingSource))}</p>
      {plan.builtCategories.length > 0 && (
        <p className="break-words">
          <span className="font-medium">{t('guided.buildCategories')}: </span>
          {plan.builtCategories.map((category, index) => (
            <span key={`${category}-${index}`}><bdi>{category}</bdi>{index < plan.builtCategories.length - 1 ? ', ' : ''}</span>
          ))}
        </p>
      )}
      {plan.missingCategories.length > 0 && (
        <p className="text-status-amber">
          {t('guided.missingCategories', { categories: plan.missingCategories.join(', ') })}
        </p>
      )}
      {plan.partialExportAvailable && (
        <p className="text-status-amber">{t('guided.partialExportAvailable')}</p>
      )}
      {plan.outputExists && (
        <p className="text-status-amber">{t('guided.outputExists')}</p>
      )}
    </section>
  );
}
