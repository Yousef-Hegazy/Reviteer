import { AlertTriangle } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { usePreflightStore } from '@/features/preflight-exceptions/store/usePreflightStore';
import { Alert, AlertDescription } from '@/shared/ui/alert';
import { Button } from '@/shared/ui/button';

export function NoMappedLayersAlert() {
  const { t } = useTranslation();

  return (
    <Alert className="min-w-0 border-status-amber-border bg-status-amber-bg px-2.5 py-2 text-status-amber">
      <AlertTriangle className="size-3.5 shrink-0" aria-hidden="true" />
      <AlertDescription className="min-w-0 gap-2 text-xs text-status-amber">
        <p className="w-full min-w-0 whitespace-normal break-words leading-snug">
          {t('revit.noMapped')}
        </p>
        <Button
          type="button"
          variant="outline"
          size="xs"
          className="h-auto max-w-full whitespace-normal break-words py-1 text-start"
          onClick={() => usePreflightStore.getState().setDrawerOpen(true)}
        >
          {t('preflight.openLayerMapper')}
        </Button>
      </AlertDescription>
    </Alert>
  );
}
