import { AlertCircle, Loader2 } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { NoMappedLayersAlert } from '@/features/project-import/components/NoMappedLayersAlert';
import { usePreflightStore } from '@/features/preflight-exceptions/store/usePreflightStore';
import type { PreflightDiagnosticsSnapshot } from '@/features/preflight-exceptions/types';
import { Alert, AlertDescription } from '@/shared/ui/alert';
import { Button } from '@/shared/ui/button';

interface SidebarDiagnosticsAlertsProps {
  hasValidatedCurrentInputs: boolean;
  isFetching: boolean;
  isError: boolean;
  onRefetch: () => void;
  diagnostics: PreflightDiagnosticsSnapshot | undefined;
  buildableCount: number;
  error: string | null;
}

export function SidebarDiagnosticsAlerts({
  hasValidatedCurrentInputs,
  isFetching,
  isError,
  onRefetch,
  diagnostics,
  buildableCount,
  error,
}: SidebarDiagnosticsAlertsProps) {
  const { t } = useTranslation();
  return (
    <>
    {hasValidatedCurrentInputs && isFetching && !diagnostics && (
      <Alert className="min-w-0 border-border bg-muted px-2.5 py-2">
        <Loader2 className="size-3.5 shrink-0 animate-spin" aria-hidden="true" />
        <AlertDescription className="min-w-0 text-xs text-muted-foreground">
          <span>{t('preflight.loadingDiagnostics')}</span>
        </AlertDescription>
      </Alert>
    )}
    {hasValidatedCurrentInputs && isError && (
      <Alert variant="destructive" className="min-w-0 border-status-red-border bg-status-red-bg px-2.5 py-2">
        <AlertCircle className="size-3.5 shrink-0" aria-hidden="true" />
        <AlertDescription className="min-w-0 gap-2 text-xs">
          <p className="w-full min-w-0 whitespace-normal break-words leading-snug">
            {t('preflight.diagnosticsLoadFailed')}
          </p>
          <div className="flex flex-wrap items-center gap-1.5">
            <Button
              type="button"
              variant="outline"
              size="xs"
              disabled={isFetching}
              onClick={() => onRefetch()}
            >
              {t('preflight.retry')}
            </Button>
            <Button
              type="button"
              variant="ghost"
              size="xs"
              onClick={() => usePreflightStore.getState().setDrawerOpen(true)}
            >
              {t('preflight.openLayerMapper')}
            </Button>
          </div>
        </AlertDescription>
      </Alert>
    )}
    {hasValidatedCurrentInputs &&
      diagnostics &&
      !isFetching &&
      !isError &&
      buildableCount === 0 &&
      error !== 'NO_MAPPED_ELEMENTS' && <NoMappedLayersAlert />}
    </>
  );
}
