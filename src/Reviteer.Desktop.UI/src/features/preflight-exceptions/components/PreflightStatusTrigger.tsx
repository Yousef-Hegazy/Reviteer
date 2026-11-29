import { AlertTriangle, CheckCircle2, OctagonAlert } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { usePreflightDiagnosticsQuery } from '@/features/preflight-exceptions/api/usePreflightExceptions';
import { usePreflightStore } from '@/features/preflight-exceptions/store/usePreflightStore';
import { Button } from '@/shared/ui/button';

export function PreflightStatusTrigger() {
  const { t } = useTranslation();
  const { data } = usePreflightDiagnosticsQuery();
  const drawerOpen = usePreflightStore((s) => s.drawerOpen);
  const setDrawerOpen = usePreflightStore((s) => s.setDrawerOpen);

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
