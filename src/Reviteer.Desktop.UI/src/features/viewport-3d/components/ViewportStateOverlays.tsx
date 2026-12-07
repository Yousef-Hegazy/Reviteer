import { AlertCircle, Box, Loader2, RefreshCw, XCircle } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { AddDrawingButton } from '@/features/project-import/components/AddDrawingButton';
import { Button } from '@/shared/ui/button';
import { Progress } from '@/shared/ui/progress';

export type ViewportStateKind = 'loading' | 'error' | 'cancelled' | 'ready' | 'empty';

interface ViewportStateOverlaysProps {
  viewportState: ViewportStateKind;
  loadingDetail: string;
  transferPercent: number | null;
  isWorkerError: boolean;
  errorInfo: { message: string; detail?: string | null };
  emptyMessage: string;
  hasDrawing: boolean;
  guidedMode: boolean;
  onCancel: () => void;
  onRetry: () => void;
}

/** Centered status cards (loading / cancelled / error / empty) and the screen-reader ready marker. */
export function ViewportStateOverlays({
  viewportState,
  loadingDetail,
  transferPercent,
  isWorkerError,
  errorInfo,
  emptyMessage,
  hasDrawing,
  guidedMode,
  onCancel,
  onRetry,
}: ViewportStateOverlaysProps) {
  const { t } = useTranslation();
  const handleCancel = onCancel;
  const handleRetry = onRetry;
  return (
    <>
  {viewportState === 'loading' && (
    <div
      role="status"
      aria-live="polite"
      data-testid="viewport-state-loading"
      className="pointer-events-none absolute inset-0 z-10 flex items-center justify-center p-6"
    >
      <div className="pointer-events-auto flex w-full max-w-sm flex-col items-center gap-2.5 rounded-lg border border-border bg-card px-5 py-4 text-center shadow-sm">
        <Loader2 className="size-5 animate-spin text-primary" aria-hidden="true" />
        <p className="text-sm font-medium text-foreground">
          {t('viewport.states.loadingTitle')}
        </p>
        <p className="text-xs text-muted-foreground">
          {loadingDetail}
        </p>
        {transferPercent !== null && (
          <Progress value={transferPercent} className="h-1.5 w-full" />
        )}
        <Button
          type="button"
          size="xs"
          variant="outline"
          onClick={handleCancel}
          className="gap-1.5 text-xs"
        >
          <XCircle className="size-3.5" aria-hidden="true" />
          <span>{t('viewport.states.cancel')}</span>
        </Button>
      </div>
    </div>
  )}

  {viewportState === 'cancelled' && (
    <div
      role="status"
      data-testid="viewport-state-cancelled"
      className="pointer-events-none absolute inset-0 z-10 flex items-center justify-center p-6"
    >
      <div className="pointer-events-auto flex max-w-sm flex-col items-center gap-2.5 rounded-lg border border-border bg-card px-5 py-4 text-center shadow-sm">
        <XCircle className="size-5 text-muted-foreground" aria-hidden="true" />
        <p className="text-sm font-medium text-foreground">
          {t('viewport.states.cancelledTitle')}
        </p>
        <p className="text-xs text-muted-foreground">
          {t('viewport.states.cancelledDesc')}
        </p>
        <Button
          type="button"
          size="sm"
          variant="outline"
          onClick={handleRetry}
          className="gap-1.5 text-xs"
        >
          <RefreshCw className="size-3.5" aria-hidden="true" />
          <span>{t('viewport.states.retry')}</span>
        </Button>
      </div>
    </div>
  )}

  {viewportState === 'error' && (
    <div
      role="alert"
      data-testid="viewport-state-error"
      className="pointer-events-none absolute inset-0 z-10 flex items-center justify-center p-6"
    >
      <div className="pointer-events-auto flex max-w-sm flex-col items-center gap-2.5 rounded-lg border border-status-red-border bg-card px-5 py-4 text-center shadow-sm">
        <AlertCircle className="size-5 text-status-red" aria-hidden="true" />
        <p className="text-sm font-medium text-foreground">
          {isWorkerError
            ? t('viewport.states.workerErrorTitle')
            : t('viewport.states.loadErrorTitle')}
        </p>
        <p className="text-xs whitespace-normal break-words text-muted-foreground">
          {errorInfo.message}
        </p>
        {errorInfo.detail && (
          <details className="w-full text-start text-xs text-muted-foreground">
            <summary className="cursor-pointer">{t('errors.details')}</summary>
            <pre className="mt-1 max-h-24 overflow-auto whitespace-pre-wrap break-all font-mono">{errorInfo.detail}</pre>
          </details>
        )}
        <Button
          type="button"
          size="sm"
          variant="outline"
          onClick={handleRetry}
          className="gap-1.5 text-xs"
        >
          <RefreshCw className="size-3.5" aria-hidden="true" />
          <span>{t('viewport.states.retry')}</span>
        </Button>
      </div>
    </div>
  )}

  {viewportState === 'empty' && (
    <div
      role="status"
      data-testid="viewport-state-empty"
      className="pointer-events-none absolute inset-0 z-10 flex items-center justify-center p-6"
    >
      <div className="pointer-events-auto flex max-w-sm flex-col items-center gap-2 rounded-lg border border-border bg-card px-5 py-4 text-center shadow-sm">
        <Box className="size-5 text-muted-foreground" aria-hidden="true" />
        <p className="text-sm font-medium text-foreground">
          {t('viewport.states.emptyTitle')}
        </p>
        <p className="text-xs text-muted-foreground">{emptyMessage}</p>
        {!hasDrawing && (
          <>
            {guidedMode && (
              <p data-testid="viewport-empty-guided-hint" className="text-xs text-muted-foreground">
                {t('viewport.states.emptyGuidedHint')}
              </p>
            )}
            <AddDrawingButton size="lg" />
          </>
        )}
      </div>
    </div>
  )}

  {viewportState === 'ready' && (
    <span data-testid="viewport-state-ready" className="sr-only">
      {t('viewport.states.readyLabel')}
    </span>
  )}
    </>
  );
}
