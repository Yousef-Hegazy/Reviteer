import { Download, FileUp, Trash2 } from 'lucide-react';
import { useMemo, useRef } from 'react';
import { useTranslation } from 'react-i18next';
import { toast } from 'sonner';
import {
  useDeleteStandardsProfileMutation,
  useImportPdfStandardsMutation,
} from '@/features/standards-profiles/api/useStandardsQueries';
import { StandardsEditorTabs } from '@/features/standards-profiles/components/StandardsEditorTabs';
import { useStandardsStore } from '@/features/standards-profiles/store/useStandardsStore';
import type { StandardsProfileItem } from '@/features/standards-profiles/types';
import { Button } from '@/shared/ui/button';

interface StandardsEditorProps {
  item: StandardsProfileItem;
  fallbackProfileId: string;
}

export function StandardsEditor({ item, fallbackProfileId }: StandardsEditorProps) {
  const { t } = useTranslation();
  const fileInputRef = useRef<HTMLInputElement>(null);

  const openPdfDrawer = useStandardsStore((s) => s.openPdfDrawer);
  const setSelectedProfileId = useStandardsStore((s) => s.setSelectedProfileId);

  const importPdfMutation = useImportPdfStandardsMutation();
  const deleteProfileMutation = useDeleteStandardsProfileMutation();

  const subtitle = useMemo(() => {
    const style = item.profile.regionalStyle;
    if (!style) return item.profile.fallbackFamily;
    return [
      style.regionName,
      style.buildingTypology,
      item.profile.complianceAdvisories?.codeReference,
    ]
      .filter(Boolean)
      .slice(0, 2)
      .join(' · ');
  }, [item]);

  const handleExport = () => {
    const blob = new Blob([JSON.stringify(item.profile, null, 2)], {
      type: 'application/json',
    });
    const url = URL.createObjectURL(blob);
    const anchor = document.createElement('a');
    anchor.href = url;
    anchor.download = `${item.id}.reviteer-profile.json`;
    anchor.click();
    URL.revokeObjectURL(url);
    toast.success(t('standards.toasts.exported', { name: item.profile.name }));
  };

  const handleImportPdfTrigger = async (fileName?: string) => {
    const targetName = fileName ?? 'Firm_CAD_Handbook_2026.pdf';
    try {
      const result = await importPdfMutation.mutateAsync(targetName);
      openPdfDrawer(result);
    } catch (error) {
      toast.error(
        error instanceof Error ? error.message : t('standards.toasts.importFailed'),
      );
    }
  };

  const handleFileChange = (event: React.ChangeEvent<HTMLInputElement>) => {
    const file = event.target.files?.[0];
    event.target.value = '';
    if (file) {
      void handleImportPdfTrigger(file.name);
    }
  };

  const handleDeleteProfile = async () => {
    if (item.isReadOnlyPreset) return;
    try {
      await deleteProfileMutation.mutateAsync(item.id);
      setSelectedProfileId(fallbackProfileId);
      toast.success(t('standards.toasts.profileDeleted', { name: item.profile.name }));
    } catch (error) {
      toast.error(
        error instanceof Error ? error.message : t('standards.toasts.deleteFailed'),
      );
    }
  };

  const advisories = item.profile.complianceAdvisories;

  return (
    <section
      aria-label={item.profile.name}
      className="flex min-w-0 flex-1 flex-col gap-6 overflow-y-auto p-10 text-start"
    >
      <input
        ref={fileInputRef}
        type="file"
        accept=".pdf,application/pdf"
        className="hidden"
        onChange={handleFileChange}
        aria-label={t('standards.actions.importPdf')}
      />

      <header className="flex flex-wrap items-start justify-between gap-4">
        <div className="space-y-1">
          <div className="flex items-baseline gap-3">
            <h1 className="text-[28px] font-semibold tracking-tight text-foreground leading-9">
              {item.profile.name}
            </h1>
            <span className="font-mono text-[11px] tabular-nums text-muted-foreground">
              {item.version}
            </span>
          </div>
          <p className="text-[13px] text-muted-foreground">{subtitle}</p>
        </div>

        <div className="flex flex-wrap items-center gap-2">
          {!item.isReadOnlyPreset && (
            <Button
              type="button"
              variant="ghost"
              size="sm"
              onClick={handleDeleteProfile}
              disabled={deleteProfileMutation.isPending}
              aria-label={t('standards.actions.deleteProfile')}
            >
              <Trash2 className="me-1.5 h-4 w-4" aria-hidden="true" />
              {t('standards.actions.deleteProfile')}
            </Button>
          )}
          <Button type="button" variant="outline" size="sm" onClick={handleExport}>
            <Download className="me-1.5 h-4 w-4" aria-hidden="true" />
            {t('standards.actions.export')}
          </Button>
          <Button
            type="button"
            size="sm"
            disabled={importPdfMutation.isPending}
            onClick={() => void handleImportPdfTrigger()}
          >
            <FileUp className="me-1.5 h-4 w-4" aria-hidden="true" />
            {t('standards.actions.importPdf')}
          </Button>
        </div>
      </header>

      <div className="grid grid-cols-2 gap-6 border-y border-border py-4 sm:grid-cols-4">
        <div className="space-y-1">
          <div className="text-xs font-medium text-muted-foreground">
            {t('standards.metrics.groundFloor')}
          </div>
          <div className="font-mono text-[13px] font-medium tabular-nums text-foreground">
            {item.profile.defaults.floorToFloorGroundMm} mm
          </div>
        </div>
        <div className="space-y-1">
          <div className="text-xs font-medium text-muted-foreground">
            {t('standards.metrics.typicalFloor')}
          </div>
          <div className="font-mono text-[13px] font-medium tabular-nums text-foreground">
            {item.profile.defaults.floorToFloorTypicalMm} mm
          </div>
        </div>
        <div className="space-y-1">
          <div className="text-xs font-medium text-muted-foreground">
            {t('standards.metrics.minBedroom')}
          </div>
          <div className="font-mono text-[13px] font-medium tabular-nums text-foreground">
            {advisories?.minBedroomAreaM2 ?? 6.5} m²
          </div>
        </div>
        <div className="space-y-1">
          <div className="text-xs font-medium text-muted-foreground">
            {t('standards.metrics.najdiParapet')}
          </div>
          <div className="font-mono text-[13px] font-medium tabular-nums text-foreground">
            {item.profile.defaults.parapetHeightMm} mm
          </div>
        </div>
      </div>

      <StandardsEditorTabs item={item} />
    </section>
  );
}
