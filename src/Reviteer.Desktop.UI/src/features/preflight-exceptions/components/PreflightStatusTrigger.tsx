import { AlertCircle, AlertTriangle, CheckCircle2, Loader2, OctagonAlert, RefreshCw } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import {
  usePreflightDiagnosticsQuery,
  usePreflightValidationState,
} from '@/features/preflight-exceptions/api/usePreflightExceptions';
import { usePreflightStore } from '@/features/preflight-exceptions/store/usePreflightStore';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import { Button } from '@/shared/ui/button';

export function PreflightStatusTrigger() {
  const { t } = useTranslation();
  const jobStatus = useProjectImportStore((s) => s.jobStatus);
  const { needsValidation } = usePreflightValidationState();
  const diagnosticsQuery = usePreflightDiagnosticsQuery();
  const { data } = diagnosticsQuery;
  const drawerOpen = usePreflightStore((s) => s.drawerOpen);
  const setDrawerOpen = usePreflightStore((s) => s.setDrawerOpen);

  const isLoading =
    jobStatus === 'validating' || (diagnosticsQuery.isFetching && !data);

  if (isLoading) {
    return (
      <div
        role="group"
        aria-label={t('preflight.summaryLabel')}
        className="flex items-center gap-1 rounded-md bg-muted p-0.5"
      >
        <Button
          type="button"
          size="xs"
          variant="ghost"
          aria-expanded={drawerOpen}
          onClick={() => setDrawerOpen(!drawerOpen)}
          className="gap-1.5 px-2.5 py-1 text-xs font-medium text-muted-foreground"
        >
          <Loader2 className="size-3.5 shrink-0 animate-spin" aria-hidden="true" />
          <span>{t('preflight.loadingShort')}</span>
        </Button>
      </div>
    );
  }

  if (diagnosticsQuery.isError) {
    return (
      <div
        role="group"
        aria-label={t('preflight.summaryLabel')}
        className="flex items-center gap-1 rounded-md bg-muted p-0.5"
      >
        <Button
          type="button"
          size="xs"
          variant="ghost"
          aria-expanded={drawerOpen}
          onClick={() => setDrawerOpen(true)}
          className="gap-1.5 bg-status-red-bg px-2.5 py-1 text-xs font-medium text-status-red hover:bg-status-red-bg/80 hover:text-status-red"
        >
          <AlertCircle className="size-3.5 shrink-0" aria-hidden="true" />
          <span>{t('preflight.diagnosticsErrorShort')}</span>
        </Button>
        <Button
          type="button"
          size="xs"
          variant="ghost"
          onClick={() => void diagnosticsQuery.refetch()}
          className="gap-1 px-2 py-1 text-xs font-medium"
        >
          <RefreshCw className="size-3 shrink-0" aria-hidden="true" />
          <span>{t('preflight.retry')}</span>
        </Button>
      </div>
    );
  }

  if (needsValidation) {
    return (
      <div
        role="group"
        aria-label={t('preflight.summaryLabel')}
        className="flex items-center gap-1 rounded-md bg-muted p-0.5"
      >
        <Button
          type="button"
          size="xs"
          variant="ghost"
          aria-expanded={drawerOpen}
          onClick={() => setDrawerOpen(!drawerOpen)}
          className="gap-1.5 px-2.5 py-1 text-xs font-medium text-muted-foreground"
        >
          <AlertTriangle className="size-3.5 shrink-0" aria-hidden="true" />
          <span>{t('preflight.validatePromptShort')}</span>
        </Button>
      </div>
    );
  }

  const readyCount = data?.readyCount ?? 0;
  const amberCount = data?.amberCount ?? 0;
  const redCount = data?.redCount ?? 0;

  return (
    <div
      role="group"
      aria-label={t('preflight.summaryLabel')}
      className="flex items-center gap-1 rounded-md bg-muted p-0.5"
    >
      <span className="inline-flex items-center gap-1.5 rounded-sm bg-status-green-bg px-2.5 py-1 text-xs font-medium text-status-green">
        <CheckCircle2 className="size-3.5 shrink-0" aria-hidden="true" />
        <span className="tabular-nums">{t('preflight.readyCount', { count: readyCount })}</span>
      </span>

      <Button
        type="button"
        size="xs"
        variant="ghost"
        aria-expanded={drawerOpen}
        onClick={() => setDrawerOpen(!drawerOpen)}
        className="gap-1.5 bg-status-amber-bg px-2.5 py-1 text-xs font-medium text-status-amber hover:bg-status-amber-bg/80 hover:text-status-amber"
      >
        <AlertTriangle className="size-3.5 shrink-0" aria-hidden="true" />
        <span className="tabular-nums">
          {t('preflight.exceptionsCount', { count: amberCount })}
        </span>
      </Button>

      {redCount > 0 && (
        <span className="inline-flex items-center gap-1.5 rounded-sm bg-status-red-bg px-2.5 py-1 text-xs font-medium text-status-red">
          <OctagonAlert className="size-3.5 shrink-0" aria-hidden="true" />
          <span className="tabular-nums">{t('preflight.blockingCount', { count: redCount })}</span>
        </span>
      )}
    </div>
  );
}
