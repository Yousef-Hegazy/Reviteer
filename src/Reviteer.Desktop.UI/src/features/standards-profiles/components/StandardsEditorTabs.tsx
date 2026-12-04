import { Filter, Search } from 'lucide-react';
import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { toast } from 'sonner';
import { useSaveStandardsProfileMutation } from '@/features/standards-profiles/api/useStandardsQueries';
import { useStandardsStore } from '@/features/standards-profiles/store/useStandardsStore';
import type {
  LayerMappingRow,
  StandardsEditorTab,
  StandardsProfileItem,
} from '@/features/standards-profiles/types';
import type {
  FirmProfileDefaults,
  FirmProfileLayerMappings,
} from '@/shared/contracts/generated';
import { Button } from '@/shared/ui/button';
import { cn } from '@/shared/ui/cn';
import { Input } from '@/shared/ui/input';
import { Switch } from '@/shared/ui/switch';
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from '@/shared/ui/table';
import { Tabs, TabsContent, TabsList, TabsTrigger } from '@/shared/ui/tabs';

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

const DEFAULT_FIELDS: ReadonlyArray<{
  key: keyof FirmProfileDefaults;
  labelKey: string;
  unit: string;
}> = [
  { key: 'floorToFloorGroundMm', labelKey: 'standards.metrics.groundFloor', unit: 'mm' },
  { key: 'floorToFloorTypicalMm', labelKey: 'standards.metrics.typicalFloor', unit: 'mm' },
  { key: 'parapetHeightMm', labelKey: 'standards.metrics.najdiParapet', unit: 'mm' },
  { key: 'doorHeadHeightMm', labelKey: 'standards.defaults.doorHead', unit: 'mm' },
  { key: 'windowSillHeightMm', labelKey: 'standards.defaults.windowSill', unit: 'mm' },
  { key: 'wetAreaSlabDropMm', labelKey: 'standards.defaults.wetAreaDrop', unit: 'mm' },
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

export function StandardsEditorTabs({ item }: { item: StandardsProfileItem }) {
  const { t } = useTranslation();
  const activeTab = useStandardsStore((s) => s.activeTab);
  const searchQuery = useStandardsStore((s) => s.searchQuery);
  const statusFilter = useStandardsStore((s) => s.statusFilter);
  const setActiveTab = useStandardsStore((s) => s.setActiveTab);
  const setSearchQuery = useStandardsStore((s) => s.setSearchQuery);
  const setStatusFilter = useStandardsStore((s) => s.setStatusFilter);

  const saveProfileMutation = useSaveStandardsProfileMutation();
  const [draftDefaults, setDraftDefaults] = useState<FirmProfileDefaults | null>(null);
  const activeDefaults = draftDefaults ?? item.profile.defaults;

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

  const handleSaveDefaults = async () => {
    try {
      await saveProfileMutation.mutateAsync({
        id: item.id,
        name: item.profile.name,
        defaults: activeDefaults,
      });
      setDraftDefaults(null);
      toast.success(t('standards.toasts.defaultsSaved'));
    } catch (error) {
      toast.error(
        error instanceof Error ? error.message : t('standards.toasts.saveFailed'),
      );
    }
  };

  const handleToggleNajdiParapet = async (checked: boolean) => {
    if (!item.profile.complianceAdvisories) return;
    try {
      await saveProfileMutation.mutateAsync({
        id: item.id,
        name: item.profile.name,
        complianceAdvisories: {
          ...item.profile.complianceAdvisories,
          requiresSteppedNajdiParapet: checked,
        },
      });
    } catch (error) {
      toast.error(
        error instanceof Error ? error.message : t('standards.toasts.saveFailed'),
      );
    }
  };

  const advisories = item.profile.complianceAdvisories;

  return (
    <Tabs
      value={activeTab}
      onValueChange={(val) => setActiveTab(val as StandardsEditorTab)}
      className="w-full"
    >
      <TabsList className="h-auto w-full justify-start gap-8 rounded-none border-b border-border bg-transparent p-0">
        {(
          [
            ['layers', 'standards.tabs.layers'],
            ['heights', 'standards.tabs.heights'],
            ['advisories', 'standards.tabs.advisories'],
            ['families', 'standards.tabs.families'],
          ] as const
        ).map(([tabKey, labelKey]) => (
          <TabsTrigger
            key={tabKey}
            value={tabKey}
            className="rounded-none border-b-2 border-transparent px-0 pb-2.5 pt-0 text-xs font-medium text-muted-foreground shadow-none data-[state=active]:border-primary data-[state=active]:bg-transparent data-[state=active]:text-foreground data-[state=active]:shadow-none"
          >
            {t(labelKey)}
          </TabsTrigger>
        ))}
      </TabsList>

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

      <TabsContent value="heights" className="mt-4 space-y-4">
        <div className="overflow-hidden rounded-sm border border-border bg-card">
          <Table>
            <TableHeader>
              <TableRow className="bg-muted/60 hover:bg-muted/60">
                <TableHead>{t('standards.defaults.colParameter')}</TableHead>
                <TableHead className="w-[180px] text-end">
                  {t('standards.defaults.colValue')}
                </TableHead>
              </TableRow>
            </TableHeader>
            <TableBody>
              {DEFAULT_FIELDS.map((field) => (
                <TableRow key={field.key}>
                  <TableCell className="text-[13px] text-foreground">
                    {t(field.labelKey)}
                  </TableCell>
                  <TableCell className="text-end">
                    <div className="inline-flex items-center justify-end gap-2">
                      <Input
                        type="number"
                        aria-label={t(field.labelKey)}
                        className="h-8 w-28 text-end font-mono text-[13px] tabular-nums"
                        value={activeDefaults[field.key]}
                        disabled={item.isReadOnlyPreset}
                        onChange={(e) => {
                          const val = Number(e.target.value);
                          if (!Number.isFinite(val)) return;
                          setDraftDefaults({ ...activeDefaults, [field.key]: val });
                        }}
                      />
                      <span className="w-7 text-xs text-muted-foreground">{field.unit}</span>
                    </div>
                  </TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
        </div>

        {!item.isReadOnlyPreset && draftDefaults && (
          <div className="flex justify-end gap-2">
            <Button
              type="button"
              variant="ghost"
              size="sm"
              onClick={() => setDraftDefaults(null)}
            >
              {t('standards.actions.cancel')}
            </Button>
            <Button
              type="button"
              size="sm"
              disabled={saveProfileMutation.isPending}
              onClick={handleSaveDefaults}
            >
              {t('standards.actions.saveChanges')}
            </Button>
          </div>
        )}
      </TabsContent>

      <TabsContent value="advisories" className="mt-4">
        <div className="overflow-hidden rounded-sm border border-border bg-card">
          <Table>
            <TableHeader>
              <TableRow className="bg-muted/60 hover:bg-muted/60">
                <TableHead>{t('standards.advisories.colRule')}</TableHead>
                <TableHead className="text-end">{t('standards.advisories.colThreshold')}</TableHead>
              </TableRow>
            </TableHeader>
            <TableBody>
              <TableRow>
                <TableCell className="text-[13px]">
                  {t('standards.advisories.maxGroundHeight')}
                </TableCell>
                <TableCell className="text-end font-mono text-xs tabular-nums">
                  {advisories?.maxGroundFloorHeightMm ?? 4500} mm
                </TableCell>
              </TableRow>
              <TableRow>
                <TableCell className="text-[13px]">
                  {t('standards.advisories.minHabitableCeiling')}
                </TableCell>
                <TableCell className="text-end font-mono text-xs tabular-nums">
                  {advisories?.minHabitableCeilingHeightMm ?? 2700} mm
                </TableCell>
              </TableRow>
              <TableRow>
                <TableCell className="text-[13px]">{t('standards.advisories.maxWwr')}</TableCell>
                <TableCell className="text-end font-mono text-xs tabular-nums">
                  {advisories?.maxSouthWestWwrPercent ?? 25}%
                </TableCell>
              </TableRow>
              <TableRow>
                <TableCell className="text-[13px]">
                  {t('standards.advisories.steppedParapet')}
                </TableCell>
                <TableCell className="text-end">
                  <Switch
                    aria-label={t('standards.advisories.steppedParapet')}
                    checked={advisories?.requiresSteppedNajdiParapet ?? false}
                    disabled={item.isReadOnlyPreset}
                    onCheckedChange={(checked) => void handleToggleNajdiParapet(checked)}
                  />
                </TableCell>
              </TableRow>
            </TableBody>
          </Table>
        </div>
      </TabsContent>

      <TabsContent value="families" className="mt-4">
        <div className="overflow-hidden rounded-sm border border-border bg-card">
          <Table>
            <TableHeader>
              <TableRow className="bg-muted/60 hover:bg-muted/60">
                <TableHead>{t('standards.families.colCategory')}</TableHead>
                <TableHead>{t('standards.families.colRevitFamily')}</TableHead>
              </TableRow>
            </TableHeader>
            <TableBody>
              {Object.entries(item.profile.familyBindings).map(([key, family]) => (
                <TableRow key={key}>
                  <TableCell className="font-mono text-xs text-muted-foreground">{key}</TableCell>
                  <TableCell className="text-[13px] text-foreground">{family}</TableCell>
                </TableRow>
              ))}
              <TableRow>
                <TableCell className="font-mono text-xs text-muted-foreground">
                  {t('standards.families.fallback')}
                </TableCell>
                <TableCell className="text-[13px] text-foreground">
                  {item.profile.fallbackFamily}
                </TableCell>
              </TableRow>
            </TableBody>
          </Table>
        </div>
      </TabsContent>
    </Tabs>
  );
}
