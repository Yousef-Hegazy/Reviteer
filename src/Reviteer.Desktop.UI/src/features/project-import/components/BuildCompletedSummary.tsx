import { ExternalLink } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { Badge } from '@/shared/ui/badge';
import { Button } from '@/shared/ui/button';
import { cn } from '@/shared/ui/cn';
import type { useOpenInRevitMutation, } from '@/features/project-import/api/useConversionPipeline';
import type { useReopenLocalBuildQaMutation } from '@/features/project-import/api/useBuildAuthority';

interface BuildCompletedSummaryProps {
  isPartialBuild: boolean;
  outputRvtPath: string | null | undefined;
  outputAvailable: boolean;
  outputPath: string;
  isLocalBuild: boolean;
  openInRevitMutation: ReturnType<typeof useOpenInRevitMutation>;
  reopenQaMutation: ReturnType<typeof useReopenLocalBuildQaMutation>;
}

export function BuildCompletedSummary({
  isPartialBuild,
  outputRvtPath,
  outputAvailable,
  outputPath,
  isLocalBuild,
  openInRevitMutation,
  reopenQaMutation,
}: BuildCompletedSummaryProps) {
  const { t } = useTranslation();
  return (
  <div className="space-y-1.5 text-xs">
    <div className="flex flex-wrap items-center gap-1.5">
      <p className={cn('font-medium', isPartialBuild ? 'text-status-amber' : 'text-status-green')}>
        {isPartialBuild ? t('projectImport.buildPartialStatus') : t('projectImport.buildSuccessStatus')}
      </p>
      {isPartialBuild && (
        <Badge
          variant="outline"
          data-testid="build-outcome-partial-badge"
          className="border-status-amber-border bg-status-amber-bg text-xs text-status-amber"
        >
          {t('preflight.regions.partialBadge')}
        </Badge>
      )}
    </div>
    {(outputRvtPath || outputAvailable) && (
      <div className="space-y-1.5">
        <p className="truncate font-mono text-xs text-muted-foreground" title={(outputRvtPath ?? outputPath)}>
          {t('projectImport.buildOutputPath', { path: (outputRvtPath ?? outputPath) })}
        </p>
        <Button
          type="button"
          variant="outline"
          size="xs"
          className="w-full justify-center gap-1.5 text-xs"
          disabled={openInRevitMutation.isPending || reopenQaMutation.isPending}
          onClick={() => {
            if (isLocalBuild) reopenQaMutation.mutate();
            else if (outputRvtPath) openInRevitMutation.mutate(outputRvtPath);
          }}
        >
          <ExternalLink className="size-3" aria-hidden="true" />
          <span>
            {reopenQaMutation.isPending || openInRevitMutation.isPending
              ? t('projectImport.openingInRevit')
              : t('projectImport.openInRevit')}
          </span>
        </Button>
        {openInRevitMutation.isSuccess && openInRevitMutation.data?.activeViewName && (
          <p className="text-xs text-status-green">
            {t('projectImport.openedInView', { view: openInRevitMutation.data.activeViewName })}
          </p>
        )}
        {openInRevitMutation.isError && (
          <p className="text-xs text-status-red">
            {openInRevitMutation.error instanceof Error
              ? openInRevitMutation.error.message
              : t('projectImport.openInRevitFailed')}
          </p>
        )}
        {reopenQaMutation.isSuccess && (
          <p className="text-xs text-status-green">
            {reopenQaMutation.data.opened
              ? t('qaReport.reopenedStatus')
              : t('qaReport.reopenFailedStatus')}
          </p>
        )}
        {reopenQaMutation.isError && (
          <p role="alert" className="text-xs text-status-red">
            {reopenQaMutation.error instanceof Error
              ? reopenQaMutation.error.message
              : t('qaReport.reopenQaUnavailable')}
          </p>
        )}
      </div>
    )}
  </div>
  );
}
