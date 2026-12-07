import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { toast } from 'sonner';
import { StandardsAdvisoriesTab } from '@/features/standards-profiles/components/StandardsAdvisoriesTab';
import { StandardsLayersTab } from '@/features/standards-profiles/components/StandardsLayersTab';
import { useSaveStandardsProfileMutation } from '@/features/standards-profiles/api/useStandardsQueries';
import { useStandardsStore } from '@/features/standards-profiles/store/useStandardsStore';
import type {
  StandardsEditorTab,
  StandardsProfileItem,
} from '@/features/standards-profiles/types';
import type {
  FirmProfileDefaults,
} from '@/shared/contracts/generated';
import { Button } from '@/shared/ui/button';
import { Input } from '@/shared/ui/input';
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from '@/shared/ui/table';
import { Tabs, TabsContent, TabsList, TabsTrigger } from '@/shared/ui/tabs';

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

export function StandardsEditorTabs({ item }: { item: StandardsProfileItem }) {
  const { t } = useTranslation();
  const activeTab = useStandardsStore((s) => s.activeTab);
  const setActiveTab = useStandardsStore((s) => s.setActiveTab);

  const saveProfileMutation = useSaveStandardsProfileMutation();
  const [draftDefaults, setDraftDefaults] = useState<FirmProfileDefaults | null>(null);
  const activeDefaults = draftDefaults ?? item.profile.defaults;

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

      <StandardsLayersTab item={item} />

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

      <StandardsAdvisoriesTab item={item} />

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