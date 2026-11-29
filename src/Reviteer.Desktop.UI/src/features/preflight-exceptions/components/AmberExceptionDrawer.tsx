import { useMemo, useState } from 'react';
import { Search } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import {
  BUILDING_SUGGESTION_CATEGORIES,
  useAcceptSuggestedMappingsMutation,
  usePreflightDiagnosticsQuery,
  useIgnoreLayersMutation,
  useResetOverridesMutation,
} from '@/features/preflight-exceptions/api/usePreflightExceptions';
import { Tier1RemapPanel } from '@/features/preflight-exceptions/components/Tier1RemapPanel';
import { Tier2TolerancePanel } from '@/features/preflight-exceptions/components/Tier2TolerancePanel';
import { Tier3WallTypePanel } from '@/features/preflight-exceptions/components/Tier3WallTypePanel';
import { usePreflightStore } from '@/features/preflight-exceptions/store/usePreflightStore';
import type {
  ExceptionFilter,
  PreflightExceptionItem,
  TierTab,
} from '@/features/preflight-exceptions/types';
import { useViewportStore } from '@/features/viewport-3d/store/useViewportStore';
import { useShellStore } from '@/shared/stores/useShellStore';
import { Badge } from '@/shared/ui/badge';
import { Button } from '@/shared/ui/button';
import { cn } from '@/shared/ui/cn';
import { Input } from '@/shared/ui/input';
import {
  Sheet,
  SheetContent,
  SheetDescription,
  SheetFooter,
  SheetHeader,
  SheetTitle,
} from '@/shared/ui/sheet';
import { Tabs, TabsContent, TabsList, TabsTrigger } from '@/shared/ui/tabs';

const FILTER_OPTIONS: { key: ExceptionFilter; labelKey: string }[] = [
  { key: 'all', labelKey: 'preflight.filters.all' },
  { key: 'UNMAPPED_LAYER', labelKey: 'preflight.filters.unmapped' },
  { key: 'FALLBACK_FAMILY', labelKey: 'preflight.filters.fallback' },
  { key: 'AMBIGUOUS_MAPPING', labelKey: 'preflight.filters.ambiguous' },
  { key: 'DEVIATION', labelKey: 'preflight.filters.deviation' },
];

export function AmberExceptionDrawer() {
  const { t } = useTranslation();
  const [expanded, setExpanded] = useState<string | null>(null);
  const [page, setPage] = useState(0);
  const locale = useShellStore((s) => s.locale);
  const drawerOpen = usePreflightStore((s) => s.drawerOpen);
  const setDrawerOpen = usePreflightStore((s) => s.setDrawerOpen);
  const activeTier = usePreflightStore((s) => s.activeTier);
  const setActiveTier = usePreflightStore((s) => s.setActiveTier);
  const reasonFilter = usePreflightStore((s) => s.reasonFilter);
  const setReasonFilter = usePreflightStore((s) => s.setReasonFilter);
  const searchQuery = usePreflightStore((s) => s.searchQuery);
  const setSearchQuery = usePreflightStore((s) => s.setSearchQuery);

  const selectedId = useViewportStore((s) => s.selected);
  const selectViewportElement = useViewportStore((s) => s.select);

  const { data } = usePreflightDiagnosticsQuery();
  const resetMutation = useResetOverridesMutation();
  const ignoreMutation = useIgnoreLayersMutation();
  const acceptSuggestionsMutation = useAcceptSuggestedMappingsMutation();

  const items = useMemo(() => data?.items ?? [], [data?.items]);

  const suggestedBuildingItems = useMemo(() => {
    const seen = new Set<string>();
    const result: PreflightExceptionItem[] = [];
    for (const item of items) {
      if (item.severity === 'green') continue;
      if (!BUILDING_SUGGESTION_CATEGORIES.has(item.suggestedCategory)) continue;
      const key = item.cadLayer.toLowerCase();
      if (seen.has(key)) continue;
      seen.add(key);
      result.push(item);
    }
    return result;
  }, [items]);

  const countsByFilter = useMemo(() => {
    const counts: Record<ExceptionFilter, number> = {
      all: items.length,
      UNMAPPED_LAYER: 0,
      FALLBACK_FAMILY: 0,
      AMBIGUOUS_MAPPING: 0,
      DEVIATION: 0,
    };
    for (const item of items) {
      if (item.reasonCode !== 'READY') {
        counts[item.reasonCode] += 1;
      }
    }
    return counts;
  }, [items]);

  const filteredItems = useMemo(() => {
    const query = searchQuery.trim().toLowerCase();
    return items.filter((item) => {
      if (reasonFilter !== 'all' && item.reasonCode !== reasonFilter) {
        return false;
      }
      if (!query) return true;
      return (
        item.elementId.toLowerCase().includes(query) ||
        item.cadLayer.toLowerCase().includes(query) ||
        item.suggestedFamily.toLowerCase().includes(query)
      );
    });
  }, [items, reasonFilter, searchQuery]);

  const groups = useMemo(() => {
    const grouped = new Map<string, typeof filteredItems>();
    for (const item of filteredItems) {
      if (item.severity === 'green') continue;
      const key = item.cadLayer.toLowerCase();
      const group = grouped.get(key) ?? [];
      group.push(item);
      grouped.set(key, group);
    }
    return Array.from(grouped.values());
  }, [filteredItems]);

  const selectedItem = useMemo(
    () =>
      items.find((item) => item.elementId === selectedId) ??
      filteredItems[0] ??
      items[0] ??
      null,
    [items, filteredItems, selectedId],
  );

  const layerMatchCount = useMemo(() => {
    if (!selectedItem) return 0;
    return items.filter(
      (item) =>
        item.cadLayer.toLowerCase() === selectedItem.cadLayer.toLowerCase() &&
        item.severity !== 'green',
    ).length;
  }, [items, selectedItem]);

  return (
    <Sheet open={drawerOpen} onOpenChange={open => { setDrawerOpen(open); if (!open) { setExpanded(null); useViewportStore.getState().focusLayer(null); } }}>
      <SheetContent
        side={locale === 'ar' ? 'left' : 'right'}
        className="flex h-full w-full flex-col gap-0 overflow-hidden p-0 text-start sm:max-w-md"
      >
        <SheetHeader className="shrink-0 border-b bg-muted p-4 pe-10 text-start">
          <SheetTitle className="text-base">{t('preflight.drawerTitle')}</SheetTitle>
          <SheetDescription className="text-xs">{t('preflight.drawerSubtitle')}</SheetDescription>
          <div className="flex flex-wrap items-center gap-2 pt-1">
            <Badge
              variant="outline"
              className="border-status-green-border bg-status-green-bg text-status-green tabular-nums"
            >
              {t('preflight.readyCount', { count: data?.readyCount ?? 0 })}
            </Badge>
            <Badge
              variant="outline"
              className="border-status-amber-border bg-status-amber-bg text-status-amber tabular-nums"
            >
              {t('preflight.amberCount', { count: data?.amberCount ?? 0 })}
            </Badge>
            <Badge
              variant="outline"
              className={cn(
                'tabular-nums',
                (data?.redCount ?? 0) > 0
                  ? 'border-status-red-border bg-status-red-bg text-status-red'
                  : 'bg-secondary text-secondary-foreground',
              )}
            >
              {t('preflight.blockingCount', { count: data?.redCount ?? 0 })}
            </Badge>
          </div>
        </SheetHeader>

        <div className="flex shrink-0 flex-col gap-2 border-b bg-card px-4 py-2.5">
          <div className="flex flex-wrap items-center gap-2">
            <Button
              type="button"
              variant="default"
              size="xs"
              className="h-auto whitespace-normal py-1 text-start"
              disabled={acceptSuggestionsMutation.isPending || suggestedBuildingItems.length === 0}
              onClick={() => acceptSuggestionsMutation.mutate(suggestedBuildingItems)}
            >
              {t('preflight.acceptSuggestedMappings')}
            </Button>
            <Button
              type="button"
              variant="outline"
              size="xs"
              className="h-auto whitespace-normal py-1 text-start"
              disabled={
                ignoreMutation.isPending ||
                !items.some((item) => item.severity !== 'green' && item.suggestedCategory === 'Ignore')
              }
              onClick={() =>
                ignoreMutation.mutate([
                  ...new Set(
                    items
                      .filter((item) => item.severity !== 'green' && item.suggestedCategory === 'Ignore')
                      .map((item) => item.cadLayer),
                  ),
                ])
              }
            >
              {t('preflight.ignoreNonBuilding')}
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

          <div
            role="group"
            aria-label={t('preflight.filterGroupLabel')}
            className="flex flex-wrap items-center gap-1"
          >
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

        <div
          data-testid="exceptions-scroll-list"
          className="min-h-0 flex-1 overflow-x-hidden overflow-y-auto px-4 py-2"
        >
          <div className="min-w-0 space-y-2">
            {groups.map((group) => {
              const item = group[0];
              const isExpanded = expanded === item.cadLayer;
              return <div key={item.cadLayer} className="min-w-0 space-y-2 rounded-md border bg-card p-2 text-xs"
                onMouseEnter={() => useViewportStore.getState().focusLayer(item.cadLayer)}
                onMouseLeave={() => useViewportStore.getState().focusLayer(expanded)}>
                <div className="flex items-center justify-between gap-2">
                  <Button type="button" variant="ghost" size="xs" className="min-w-0 truncate" onClick={() => { setPage(0); setExpanded(isExpanded ? null : item.cadLayer); useViewportStore.getState().focusLayer(isExpanded ? null : item.cadLayer); }} aria-expanded={isExpanded}>
                    <span className="truncate font-mono">{item.cadLayer}</span> · {t('preflight.layerElements', { count: new Set(group.map(x => x.elementId)).size })}
                  </Button>
                  <Badge variant="secondary" className="shrink-0">{t('preflight.filters.unmapped', {count: group.length})}</Badge>
                </div>
                <p className="text-muted-foreground">{item.suggestedCategory === 'Ignore' ? t('preflight.suggestIgnore') : item.suggestedCategory && item.suggestedCategory !== 'Review' ? t('preflight.suggestMap', {category: item.suggestedCategory}) : t('preflight.suggestReview')}</p>
                <div className="flex flex-wrap items-center gap-1.5">
                  <Button type="button" size="xs" variant="outline" onClick={() => { selectViewportElement(item.elementId); setActiveTier('tier1'); useViewportStore.getState().focusLayer(item.cadLayer); }}>{t('preflight.mapLayer')}</Button>
                  <Button type="button" size="xs" variant="ghost" disabled={ignoreMutation.isPending} onClick={() => ignoreMutation.mutate([item.cadLayer])}>{t('preflight.ignore')}</Button>
                </div>
                {isExpanded && <div className="space-y-1 border-t pt-2">{group.slice(page * 50, (page + 1) * 50).map(child => <Button key={child.id} type="button" size="xs" variant="ghost" className="w-full justify-start font-mono" onClick={() => selectViewportElement(child.elementId)}>{child.elementId}</Button>)}<div className="flex gap-2"><Button type="button" variant="ghost" size="xs" disabled={page === 0} onClick={() => setPage(page - 1)}>{t('preflight.previous')}</Button><Button type="button" variant="ghost" size="xs" disabled={(page + 1) * 50 >= group.length} onClick={() => setPage(page + 1)}>{t('preflight.next')}</Button></div></div>}
              </div>;
            })}
            {groups.length === 0 && <p className="py-6 text-center text-xs text-muted-foreground">{t('preflight.emptyResults')}</p>}
          </div>
        </div>

        <div className="max-h-[45%] shrink-0 overflow-y-auto border-t bg-muted px-4 py-3">
          <Tabs value={activeTier} onValueChange={(v) => setActiveTier(v as TierTab)}>
            <TabsList className="grid w-full grid-cols-3">
              <TabsTrigger value="tier1" className="text-xs">
                {t('preflight.tiers.tier1')}
              </TabsTrigger>
              <TabsTrigger value="tier2" className="text-xs">
                {t('preflight.tiers.tier2')}
              </TabsTrigger>
              <TabsTrigger value="tier3" className="text-xs">
                {t('preflight.tiers.tier3')}
              </TabsTrigger>
            </TabsList>
            <TabsContent value="tier1" className="mt-2">
              <Tier1RemapPanel item={selectedItem} layerMatchCount={layerMatchCount} />
            </TabsContent>
            <TabsContent value="tier2" className="mt-2">
              <Tier2TolerancePanel />
            </TabsContent>
            <TabsContent value="tier3" className="mt-2">
              <Tier3WallTypePanel item={selectedItem} />
            </TabsContent>
          </Tabs>
        </div>

        <SheetFooter className="shrink-0 flex-row items-center gap-2 border-t bg-muted p-4">
          <Button
            type="button"
            size="sm"
            variant="outline"
            disabled={resetMutation.isPending}
            onClick={() => resetMutation.mutate()}
            className="text-xs"
          >
            {t('preflight.resetOverrides')}
          </Button>
          <Button
            type="button"
            size="sm"
            variant="default"
            onClick={() => setDrawerOpen(false)}
            className="flex-1 text-xs"
          >
            {t('preflight.acceptAndBuild')}
          </Button>
        </SheetFooter>
      </SheetContent>
    </Sheet>
  );
}
