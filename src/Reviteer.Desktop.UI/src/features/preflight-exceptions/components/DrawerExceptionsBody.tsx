import { AlertCircle, CheckCircle2, Loader2 } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { RegionSelectorAlert } from '@/features/preflight-exceptions/components/RegionSelectorAlert';
import type {
  PreflightExceptionItem,
  PreflightRegionSummary,
} from '@/features/preflight-exceptions/types';
import { useViewportStore } from '@/features/viewport-3d/store/useViewportStore';
import { Alert, AlertDescription } from '@/shared/ui/alert';
import { Badge } from '@/shared/ui/badge';
import { Button } from '@/shared/ui/button';

interface DrawerExceptionsBodyProps {
  isLoadingDiagnostics: boolean;
  isRefreshingDiagnostics: boolean;
  isDiagnosticsError: boolean;
  diagnosticsError: unknown;
  isDiagnosticsFetching: boolean;
  needsValidation: boolean;
  canValidate: boolean;
  isValidatePending: boolean;
  isIgnorePending: boolean;
  isGenuinelyClean: boolean;
  groups: readonly PreflightExceptionItem[][];
  regions?: readonly PreflightRegionSummary[];
  expanded: string | null;
  page: number;
  onRetryDiagnostics: () => void;
  onValidate: () => void;
  onToggleLayer: (layer: string, isExpanded: boolean) => void;
  onMapLayer: (elementId: string, layer: string) => void;
  onIgnoreLayer: (layer: string) => void;
  onKeepOnlyRegion: (region: PreflightRegionSummary) => void;
  onExcludeRegion: (region: PreflightRegionSummary) => void;
  onSelectElement: (elementId: string) => void;
  onPageChange: (nextPage: number) => void;
}

export function DrawerExceptionsBody({
  isLoadingDiagnostics,
  isRefreshingDiagnostics,
  isDiagnosticsError,
  diagnosticsError,
  isDiagnosticsFetching,
  needsValidation,
  canValidate,
  isValidatePending,
  isIgnorePending,
  isGenuinelyClean,
  groups,
  regions = [],
  expanded,
  page,
  onRetryDiagnostics,
  onValidate,
  onToggleLayer,
  onMapLayer,
  onIgnoreLayer,
  onKeepOnlyRegion,
  onExcludeRegion,
  onSelectElement,
  onPageChange,
}: DrawerExceptionsBodyProps) {
  const { t } = useTranslation();

  return (
    <div
      data-testid="exceptions-scroll-list"
      className="min-h-0 flex-1 overflow-x-hidden overflow-y-auto px-4 py-2"
    >
      <div className="min-w-0 space-y-2">
        {isLoadingDiagnostics ? (
          <div className="flex flex-col items-center justify-center gap-2 py-8 text-xs text-muted-foreground">
            <Loader2 className="size-5 animate-spin text-primary" aria-hidden="true" />
            <p>{t('preflight.loadingDiagnostics')}</p>
          </div>
        ) : isDiagnosticsError ? (
          <Alert variant="destructive" className="border-status-red-border bg-status-red-bg">
            <AlertCircle className="size-4 shrink-0" aria-hidden="true" />
            <AlertDescription className="gap-2 text-xs">
              <p className="font-medium">{t('preflight.diagnosticsLoadFailed')}</p>
              {diagnosticsError instanceof Error && diagnosticsError.message && (
                <p className="font-mono text-[11px]">{diagnosticsError.message}</p>
              )}
              <Button
                type="button"
                size="xs"
                variant="outline"
                disabled={isDiagnosticsFetching}
                onClick={onRetryDiagnostics}
              >
                {t('preflight.retry')}
              </Button>
            </AlertDescription>
          </Alert>
        ) : needsValidation ? (
          <Alert className="border-border bg-muted">
            <AlertCircle className="size-4 shrink-0" aria-hidden="true" />
            <AlertDescription className="gap-2 text-xs">
              <p>{t('preflight.validationRequired')}</p>
              <Button
                type="button"
                size="xs"
                variant="outline"
                disabled={!canValidate || isValidatePending}
                onClick={onValidate}
              >
                {t('projectImport.validate')}
              </Button>
            </AlertDescription>
          </Alert>
        ) : (
          <>
            {isRefreshingDiagnostics && (
              <div className="flex items-center gap-1.5 rounded-md border bg-muted px-2.5 py-1.5 text-xs text-muted-foreground">
                <Loader2 className="size-3.5 animate-spin" aria-hidden="true" />
                <span>{t('preflight.loadingDiagnostics')}</span>
              </div>
            )}
            <RegionSelectorAlert
              regions={regions}
              disabled={isIgnorePending}
              onKeepOnly={onKeepOnlyRegion}
              onExclude={onExcludeRegion}
            />
            {groups.map((group) => {
              const item = group[0];
              const isExpanded = expanded === item.cadLayer;
              return (
                <div
                  key={item.cadLayer}
                  className="min-w-0 space-y-2 rounded-md border bg-card p-2 text-xs"
                  onMouseEnter={() => useViewportStore.getState().focusLayer(item.cadLayer)}
                  onMouseLeave={() => useViewportStore.getState().focusLayer(expanded)}
                >
                  <div className="flex items-center justify-between gap-2">
                    <Button
                      type="button"
                      variant="ghost"
                      size="xs"
                      className="min-w-0 truncate"
                      onClick={() => onToggleLayer(item.cadLayer, isExpanded)}
                      aria-expanded={isExpanded}
                    >
                      <span className="truncate font-mono">{item.cadLayer}</span> ·{' '}
                      {t('preflight.layerElements', {
                        count: new Set(group.map((x) => x.elementId)).size,
                      })}
                    </Button>
                    <Badge variant="secondary" className="shrink-0">
                      {t('preflight.filters.unmapped', { count: group.length })}
                    </Badge>
                  </div>
                  <p className="text-muted-foreground">
                    {item.suggestedCategory === 'Ignore'
                      ? t('preflight.suggestIgnore')
                      : item.suggestedCategory && item.suggestedCategory !== 'Review'
                        ? t('preflight.suggestMap', { category: item.suggestedCategory })
                        : t('preflight.suggestReview')}
                  </p>
                  <div className="flex flex-wrap items-center gap-1.5">
                    <Button
                      type="button"
                      size="xs"
                      variant="outline"
                      onClick={() => onMapLayer(item.elementId, item.cadLayer)}
                    >
                      {t('preflight.mapLayer')}
                    </Button>
                    <Button
                      type="button"
                      size="xs"
                      variant="ghost"
                      disabled={isIgnorePending}
                      onClick={() => onIgnoreLayer(item.cadLayer)}
                    >
                      {t('preflight.ignore')}
                    </Button>
                  </div>
                  {isExpanded && (
                    <div className="space-y-1 border-t pt-2">
                      {group.slice(page * 50, (page + 1) * 50).map((child) => (
                        <Button
                          key={child.id}
                          type="button"
                          size="xs"
                          variant="ghost"
                          className="w-full justify-start font-mono"
                          onClick={() => onSelectElement(child.elementId)}
                        >
                          {child.elementId}
                        </Button>
                      ))}
                      <div className="flex gap-2">
                        <Button
                          type="button"
                          variant="ghost"
                          size="xs"
                          disabled={page === 0}
                          onClick={() => onPageChange(page - 1)}
                        >
                          {t('preflight.previous')}
                        </Button>
                        <Button
                          type="button"
                          variant="ghost"
                          size="xs"
                          disabled={(page + 1) * 50 >= group.length}
                          onClick={() => onPageChange(page + 1)}
                        >
                          {t('preflight.next')}
                        </Button>
                      </div>
                    </div>
                  )}
                </div>
              );
            })}
            {isGenuinelyClean && (
              <Alert className="border-status-green-border bg-status-green-bg text-status-green">
                <CheckCircle2 className="size-4 shrink-0" aria-hidden="true" />
                <AlertDescription className="text-xs text-status-green">
                  {t('preflight.cleanResult')}
                </AlertDescription>
              </Alert>
            )}
            {groups.length === 0 && !isGenuinelyClean && (
              <p className="py-6 text-center text-xs text-muted-foreground">
                {t('preflight.emptyResults')}
              </p>
            )}
          </>
        )}
      </div>
    </div>
  );
}
