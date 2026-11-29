import { useMemo } from 'react';
import { Search } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import {
  usePreflightDiagnosticsQuery,
  useResetOverridesMutation,
} from '@/features/preflight-exceptions/api/usePreflightExceptions';
import { Tier1RemapPanel } from '@/features/preflight-exceptions/components/Tier1RemapPanel';
import { Tier2TolerancePanel } from '@/features/preflight-exceptions/components/Tier2TolerancePanel';
import { Tier3WallTypePanel } from '@/features/preflight-exceptions/components/Tier3WallTypePanel';
import { usePreflightStore } from '@/features/preflight-exceptions/store/usePreflightStore';
import type { ExceptionFilter, PreflightReasonCode, TierTab } from '@/features/preflight-exceptions/types';
import { useViewportStore } from '@/features/viewport-3d/store/useViewportStore';
import { useShellStore } from '@/shared/stores/useShellStore';
import { Badge } from '@/shared/ui/badge';
import { Button } from '@/shared/ui/button';
import { cn } from '@/shared/ui/cn';
import { Input } from '@/shared/ui/input';
import { ScrollArea } from '@/shared/ui/scroll-area';
import {
  Sheet,
  SheetContent,
  SheetDescription,
  SheetFooter,
  SheetHeader,
  SheetTitle,
} from '@/shared/ui/sheet';
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from '@/shared/ui/table';
import { Tabs, TabsContent, TabsList, TabsTrigger } from '@/shared/ui/tabs';

const FILTER_OPTIONS: { key: ExceptionFilter; labelKey: string }[] = [
  { key: 'all', labelKey: 'preflight.filters.all' },
  { key: 'UNMAPPED_LAYER', labelKey: 'preflight.filters.unmapped' },
  { key: 'FALLBACK_FAMILY', labelKey: 'preflight.filters.fallback' },
  { key: 'AMBIGUOUS_MAPPING', labelKey: 'preflight.filters.ambiguous' },
  { key: 'DEVIATION', labelKey: 'preflight.filters.deviation' },
];

const REASON_LABEL_KEY: Record<PreflightReasonCode, string> = {
  READY: 'preflight.reasons.ready',
  UNMAPPED_LAYER: 'preflight.reasons.unmapped',
  FALLBACK_FAMILY: 'preflight.reasons.fallback',
  AMBIGUOUS_MAPPING: 'preflight.reasons.ambiguous',
  DEVIATION: 'preflight.reasons.deviation',
};

export function AmberExceptionDrawer() {
  const { t } = useTranslation();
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

  const items = useMemo(() => data?.items ?? [], [data?.items]);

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
    <Sheet open={drawerOpen} onOpenChange={setDrawerOpen}>
      <SheetContent
        side={locale === 'ar' ? 'left' : 'right'}
        className="flex w-full flex-col gap-0 p-0 text-start sm:max-w-md"
      >
        <SheetHeader className="border-b bg-muted p-4 text-start">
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

        <div className="flex flex-col gap-2 border-b bg-card px-4 py-2.5">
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

        <ScrollArea className="min-h-0 flex-1 px-4 py-2">
          <Table>
            <TableHeader>
              <TableRow>
                <TableHead className="text-start text-xs">{t('preflight.columns.element')}</TableHead>
                <TableHead className="text-start text-xs">{t('preflight.columns.layer')}</TableHead>
                <TableHead className="text-start text-xs">{t('preflight.columns.reason')}</TableHead>
                <TableHead className="text-start text-xs">{t('preflight.columns.fix')}</TableHead>
              </TableRow>
            </TableHeader>
            <TableBody>
              {filteredItems.map((item) => {
                const isSelected = selectedItem?.elementId === item.elementId;
                return (
                  <TableRow
                    key={item.id}
                    data-state={isSelected ? 'selected' : undefined}
                    onClick={() => selectViewportElement(item.elementId)}
                    className={cn(
                      'cursor-pointer text-xs',
                      isSelected && 'bg-accent text-accent-foreground hover:bg-accent',
                    )}
                  >
                    <TableCell className="font-mono font-medium">{item.elementId}</TableCell>
                    <TableCell className="font-mono">{item.cadLayer}</TableCell>
                    <TableCell>
                      <Badge
                        variant="outline"
                        className={cn(
                          'text-xs',
                          item.severity === 'green'
                            ? 'border-status-green-border bg-status-green-bg text-status-green'
                            : 'border-status-amber-border bg-status-amber-bg text-status-amber',
                        )}
                      >
                        {t(REASON_LABEL_KEY[item.reasonCode])}
                      </Badge>
                    </TableCell>
                    <TableCell className="max-w-36 truncate">{item.suggestedFamily}</TableCell>
                  </TableRow>
                );
              })}
              {filteredItems.length === 0 && (
                <TableRow>
                  <TableCell colSpan={4} className="py-6 text-center text-xs text-muted-foreground">
                    {t('preflight.emptyResults')}
                  </TableCell>
                </TableRow>
              )}
            </TableBody>
          </Table>
        </ScrollArea>

        <div className="border-t bg-muted px-4 py-3">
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

        <SheetFooter className="flex-row items-center gap-2 border-t bg-muted p-4">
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
