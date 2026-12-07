import { Loader2, Maximize2, Minimize2, Search, SlidersHorizontal } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { usePreflightStore } from '@/features/preflight-exceptions/store/usePreflightStore';
import type { ExceptionFilter, PreflightExceptionItem } from '@/features/preflight-exceptions/types';
import { Badge } from '@/shared/ui/badge';
import { Button } from '@/shared/ui/button';
import { cn } from '@/shared/ui/cn';
import { Input } from '@/shared/ui/input';
import { SheetDescription, SheetHeader, SheetTitle } from '@/shared/ui/sheet';

const FILTER_OPTIONS: { key: ExceptionFilter; labelKey: string }[] = [
  { key: 'all', labelKey: 'preflight.filters.all' },
  { key: 'UNMAPPED_LAYER', labelKey: 'preflight.filters.unmapped' },
  { key: 'FALLBACK_FAMILY', labelKey: 'preflight.filters.fallback' },
  { key: 'AMBIGUOUS_MAPPING', labelKey: 'preflight.filters.ambiguous' },
  { key: 'DEVIATION', labelKey: 'preflight.filters.deviation' },
];

interface DrawerHeaderSectionProps {
  isLoadingDiagnostics: boolean;
  isDiagnosticsError: boolean;
  needsValidation: boolean;
  readyCount: number;
  amberCount: number;
  redCount: number;
}

export function DrawerHeaderSection({
  isLoadingDiagnostics,
  isDiagnosticsError,
  needsValidation,
  readyCount,
  amberCount,
  redCount,
}: DrawerHeaderSectionProps) {
  const { t } = useTranslation();
  const editorOpen = usePreflightStore((s) => s.editorOpen);
  const setEditorOpen = usePreflightStore((s) => s.setEditorOpen);
  const expandedReview = usePreflightStore((s) => s.expandedReview);
  const setExpandedReview = usePreflightStore((s) => s.setExpandedReview);

  return (
    <SheetHeader className="shrink-0 border-b bg-muted p-3 pe-10 text-start">
      <div className="flex items-start justify-between gap-2">
        <div className="min-w-0">
          <SheetTitle className="text-base">{t('preflight.drawerTitle')}</SheetTitle>
          <SheetDescription className="text-xs">{t('preflight.drawerSubtitle')}</SheetDescription>
        </div>
        <div className="flex shrink-0 items-center gap-1">
          <Button
            type="button"
            size="xs"
            variant={editorOpen ? 'secondary' : 'outline'}
            data-testid="toggle-mapping-editor"
            aria-expanded={editorOpen}
            onClick={() => setEditorOpen(!editorOpen)}
            className="gap-1 text-xs"
          >
            <SlidersHorizontal className="size-3" aria-hidden="true" />
            <span>{editorOpen ? t('preflight.hideEditor') : t('preflight.showEditor')}</span>
          </Button>
          <Button
            type="button"
            size="xs"
            variant={expandedReview ? 'secondary' : 'ghost'}
            data-testid="toggle-expanded-review"
            aria-pressed={expandedReview}
            aria-label={expandedReview ? t('preflight.collapseReview') : t('preflight.expandReview')}
            title={expandedReview ? t('preflight.collapseReview') : t('preflight.expandReview')}
            onClick={() => setExpandedReview(!expandedReview)}
          >
            {expandedReview ? (
              <Minimize2 className="size-3.5" aria-hidden="true" />
            ) : (
              <Maximize2 className="size-3.5" aria-hidden="true" />
            )}
          </Button>
        </div>
      </div>
      <div className="flex flex-wrap items-center gap-2 pt-1">
        {isLoadingDiagnostics && (
          <Badge variant="outline" className="gap-1.5 bg-card text-muted-foreground">
            <Loader2 className="size-3 animate-spin" aria-hidden="true" />
            <span>{t('preflight.loadingDiagnostics')}</span>
          </Badge>
        )}
        {!isLoadingDiagnostics && isDiagnosticsError && (
          <Badge variant="outline" className="border-status-red-border bg-status-red-bg text-status-red">
            {t('preflight.diagnosticsErrorShort')}
          </Badge>
        )}
        {!isLoadingDiagnostics && !isDiagnosticsError && needsValidation && (
          <Badge variant="outline" className="bg-card text-muted-foreground">
            {t('preflight.validatePromptShort')}
          </Badge>
        )}
        {!isLoadingDiagnostics && !isDiagnosticsError && !needsValidation && (
          <>
            <Badge variant="outline" className="border-status-green-border bg-status-green-bg text-status-green tabular-nums">
              {t('preflight.readyCount', { count: readyCount })}
            </Badge>
            <Badge variant="outline" className="border-status-amber-border bg-status-amber-bg text-status-amber tabular-nums">
              {t('preflight.amberCount', { count: amberCount })}
            </Badge>
            <Badge
              variant="outline"
              className={cn(
                'tabular-nums',
                redCount > 0 ? 'border-status-red-border bg-status-red-bg text-status-red' : 'bg-secondary text-secondary-foreground',
              )}
            >
              {t('preflight.blockingCount', { count: redCount })}
            </Badge>
          </>
        )}
      </div>
    </SheetHeader>
  );
}

interface DrawerToolbarSectionProps {
  isBuildSubmitting: boolean;
  isAcceptPending: boolean;
  isIgnorePending: boolean;
  suggestedBuildingItems: readonly PreflightExceptionItem[];
  nonBuildingIgnoreSummary: { layers: string[]; layerCount: number; elementCount: number };
  countsByFilter: Record<ExceptionFilter, number>;
  onAcceptSuggested: () => void;
  onIgnoreNonBuilding: () => void;
}

export function DrawerToolbarSection({
  isBuildSubmitting,
  isAcceptPending,
  isIgnorePending,
  suggestedBuildingItems,
  nonBuildingIgnoreSummary,
  countsByFilter,
  onAcceptSuggested,
  onIgnoreNonBuilding,
}: DrawerToolbarSectionProps) {
  const { t } = useTranslation();
  const reasonFilter = usePreflightStore((s) => s.reasonFilter);
  const setReasonFilter = usePreflightStore((s) => s.setReasonFilter);
  const searchQuery = usePreflightStore((s) => s.searchQuery);
  const setSearchQuery = usePreflightStore((s) => s.setSearchQuery);

  return (
    <div className="flex shrink-0 flex-col gap-2 border-b bg-card px-4 py-2.5">
      <div className="flex flex-wrap items-center gap-2">
        <Button
          type="button"
          variant="default"
          size="xs"
          className="h-auto whitespace-normal py-1 text-start"
          disabled={isBuildSubmitting || isAcceptPending || suggestedBuildingItems.length === 0}
          onClick={onAcceptSuggested}
        >
          {t('preflight.acceptSuggestedMappings')}
        </Button>
        <Button
          type="button"
          variant="outline"
          size="xs"
          className="h-auto whitespace-normal py-1 text-start"
          disabled={isBuildSubmitting || isIgnorePending || nonBuildingIgnoreSummary.layerCount === 0}
          onClick={onIgnoreNonBuilding}
        >
          {t('preflight.ignoreNonBuilding', {
            layerCount: nonBuildingIgnoreSummary.layerCount,
            elementCount: nonBuildingIgnoreSummary.elementCount,
          })}
        </Button>
      </div>
      <div className="relative">
        <Search
          className="pointer-events-none absolute top-1/2 start-2.5 size-3.5 -translate-y-1/2 text-muted-foreground"
          aria-hidden="true"
        />
        <Input
          value={searchQuery}
          onChange={(e) => setSearchQuery(e.target.value)}
          placeholder={t('preflight.searchPlaceholder')}
          aria-label={t('preflight.searchPlaceholder')}
          className="h-8 ps-8 text-xs"
        />
      </div>

      <div role="group" aria-label={t('preflight.filterGroupLabel')} className="flex flex-wrap items-center gap-1">
        {FILTER_OPTIONS.map((option) => {
          const active = reasonFilter === option.key;
          return (
            <Button
              key={option.key}
              type="button"
              size="xs"
              variant={active ? 'default' : 'secondary'}
              aria-pressed={active}
              onClick={() => setReasonFilter(option.key)}
              className="text-xs tabular-nums"
            >
              {t(option.labelKey, { count: countsByFilter[option.key] })}
            </Button>
          );
        })}
      </div>
    </div>
  );
}
