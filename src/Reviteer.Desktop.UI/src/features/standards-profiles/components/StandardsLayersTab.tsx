import { Filter, Search } from 'lucide-react';
import { useMemo } from 'react';
import { useTranslation } from 'react-i18next';
import { useStandardsStore } from '@/features/standards-profiles/store/useStandardsStore';
import type { LayerMappingRow, StandardsProfileItem } from '@/features/standards-profiles/types';
import type { FirmProfileLayerMappings } from '@/shared/contracts/generated';
import { Button } from '@/shared/ui/button';
import { cn } from '@/shared/ui/cn';
import { Input } from '@/shared/ui/input';
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from '@/shared/ui/table';
import { TabsContent } from '@/shared/ui/tabs';

const LAYER_META: ReadonlyArray<{
  key: keyof FirmProfileLayerMappings;
  labelKey: string;
}> = [
  { key: 'wallsExterior', labelKey: 'standards.elements.wallsExterior' },
  { key: 'wallsInterior', labelKey: 'standards.elements.wallsInterior' },
  { key: 'parapets', labelKey: 'standards.elements.parapets' },
  { key: 'doors', labelKey: 'standards.elements.doors' },
  { key: 'windows', labelKey: 'standards.elements.windows' },
  { key: 'columns', labelKey: 'standards.elements.columns' },
  { key: 'slabs', labelKey: 'standards.elements.slabs' },
];

function buildLayerRows(item: StandardsProfileItem): LayerMappingRow[] {
  const rows: LayerMappingRow[] = [];
  const mappings = item.profile.layerMappings;
  const bindings = item.profile.familyBindings;

  for (const meta of LAYER_META) {
    const layers = mappings[meta.key] ?? [];
    for (const cadLayer of layers) {
      const boundFamily = bindings[meta.key] ?? item.profile.fallbackFamily;
      rows.push({
        id: `${meta.key}:${cadLayer}`,
        cadLayer,
        categoryKey: meta.key,
        elementLabelKey: meta.labelKey,
        revitType: boundFamily,
        status: meta.key === 'parapets' ? 'review' : 'mapped',
      });
    }
  }
  return rows;
}

export function StandardsLayersTab({ item }: { item: StandardsProfileItem }) {
  const { t } = useTranslation();
  const searchQuery = useStandardsStore((s) => s.searchQuery);
  const statusFilter = useStandardsStore((s) => s.statusFilter);
  const setSearchQuery = useStandardsStore((s) => s.setSearchQuery);
  const setStatusFilter = useStandardsStore((s) => s.setStatusFilter);

  const layerRows = useMemo(() => buildLayerRows(item), [item]);
  const filteredRows = useMemo(() => {
    const q = searchQuery.trim().toLowerCase();
    return layerRows.filter((row) => {
      if (statusFilter !== 'all' && row.status !== statusFilter) return false;
      if (!q) return true;
      return (
        row.cadLayer.toLowerCase().includes(q) ||
        row.revitType.toLowerCase().includes(q) ||
        t(row.elementLabelKey).toLowerCase().includes(q)
      );
    });
  }, [layerRows, searchQuery, statusFilter, t]);

  return (
      <TabsContent value="layers" className="mt-4 space-y-4">
        <div className="flex flex-wrap items-center justify-between gap-3">
          <div className="relative w-full max-w-xs">
            <Search
              className="pointer-events-none absolute start-3 top-1/2 h-4 w-4 -translate-y-1/2 text-muted-foreground"
              aria-hidden="true"
            />
            <Input
              value={searchQuery}
              onChange={(e) => setSearchQuery(e.target.value)}
              placeholder={t('standards.table.filterPlaceholder')}
              className="h-8 ps-9 text-[13px]"
            />
          </div>

          <Button
            type="button"
            variant="outline"
            size="sm"
            onClick={() =>
              setStatusFilter(
                statusFilter === 'all'
                  ? 'mapped'
                  : statusFilter === 'mapped'
                    ? 'review'
                    : 'all',
              )
            }
          >
            <Filter className="me-1.5 h-3.5 w-3.5" aria-hidden="true" />
            {statusFilter === 'all'
              ? t('standards.table.allStatuses')
              : statusFilter === 'mapped'
                ? t('standards.table.statusMapped')
                : t('standards.table.statusReview')}
          </Button>
        </div>

        <div className="overflow-hidden rounded-sm border border-border bg-card">
          <Table className="table-fixed">
            <TableHeader>
              <TableRow className="bg-muted/60 hover:bg-muted/60">
                <TableHead className="w-[22%] px-4">{t('standards.table.colCadLayer')}</TableHead>
                <TableHead className="w-[24%] px-4">{t('standards.table.colElement')}</TableHead>
                <TableHead className="w-[38%] px-4">{t('standards.table.colRevitType')}</TableHead>
                <TableHead className="w-[16%] px-4 text-end">{t('standards.table.colStatus')}</TableHead>
              </TableRow>
            </TableHeader>
            <TableBody>
              {filteredRows.map((row) => (
                <TableRow key={row.id}>
                  <TableCell className="px-4 font-mono text-xs text-foreground">
                    {row.cadLayer}
                  </TableCell>
                  <TableCell className="px-4 text-[13px] text-foreground">
                    {t(row.elementLabelKey)}
                  </TableCell>
                  <TableCell className="truncate px-4 text-[13px] text-muted-foreground">
                    {row.revitType}
                  </TableCell>
                  <TableCell className="px-4 text-end">
                    <span className="inline-flex items-center gap-1.5 text-xs text-foreground">
                      <span
                        className={cn(
                          'h-2 w-2 rounded-full',
                          row.status === 'mapped' ? 'bg-status-green' : 'bg-status-amber',
                        )}
                        aria-hidden="true"
                      />
                      {row.status === 'mapped'
                        ? t('standards.table.statusMapped')
                        : t('standards.table.statusReview')}
                    </span>
                  </TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
        </div>
      </TabsContent>
  );
}
