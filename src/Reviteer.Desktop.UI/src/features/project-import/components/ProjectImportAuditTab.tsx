import { useTranslation } from 'react-i18next';
import { PreflightSummaryCard } from '@/features/preflight-exceptions/components/PreflightSummaryCard';
import { usePreflightStore } from '@/features/preflight-exceptions/store/usePreflightStore';
import type { PreflightDiagnosticsSnapshot } from '@/features/preflight-exceptions/types';
import { Alert, AlertDescription } from '@/shared/ui/alert';
import { Button } from '@/shared/ui/button';

interface ProjectImportAuditTabProps {
  diagnostics: PreflightDiagnosticsSnapshot | undefined;
  buildableCount: number;
}

export function ProjectImportAuditTab({ diagnostics, buildableCount }: ProjectImportAuditTabProps) {
  const { t } = useTranslation();
  return (
      <div className="min-w-0 space-y-2 p-3">
        {diagnostics ? (
          <PreflightSummaryCard
            buildSummary={diagnostics.buildSummary}
            excludedSummary={diagnostics.excludedSummary}
            unknownLayers={diagnostics.unknownLayers}
            regions={diagnostics.regions}
            selectedRegionId={diagnostics.selectedRegionId}
            amberCount={diagnostics.amberCount}
            canBuildModel={diagnostics.redCount === 0 && buildableCount > 0}
          />
        ) : (
          <Alert className="min-w-0 border-border bg-muted px-2.5 py-2">
            <AlertDescription className="min-w-0 text-xs text-muted-foreground">
              {t('preflight.validationRequired')}
            </AlertDescription>
          </Alert>
        )}
        <Button
          type="button"
          variant="outline"
          size="sm"
          className="w-full"
          onClick={() => usePreflightStore.getState().setDrawerOpen(true)}
        >
          {t('preflight.openLayerMapper')}
        </Button>
      </div>
  );
}
