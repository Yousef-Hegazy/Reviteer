import { AlertCircle, RefreshCw } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { Alert, AlertDescription } from '@/shared/ui/alert';
import { Button } from '@/shared/ui/button';

interface OutputPickerErrorAlertProps {
  error: unknown;
  disabled?: boolean;
  onRetry: () => void;
}

export function OutputPickerErrorAlert({
  error,
  disabled = false,
  onRetry,
}: OutputPickerErrorAlertProps) {
  const { t } = useTranslation();
  const detail = error instanceof Error ? error.message.trim() : '';

  return (
    <Alert
      variant="destructive"
      className="min-w-0 border-status-red-border bg-status-red-bg px-2.5 py-2"
    >
      <AlertCircle className="size-3.5 shrink-0" aria-hidden="true" />
      <AlertDescription className="min-w-0 space-y-1.5 text-xs">
        <p className="whitespace-normal break-words font-medium">
          {t('projectImport.browseOutputFailed')}
        </p>
        {detail && <p className="whitespace-normal break-words font-mono text-[11px]">{detail}</p>}
        <Button
          type="button"
          variant="outline"
          size="xs"
          disabled={disabled}
          onClick={onRetry}
          className="gap-1"
        >
          <RefreshCw className="size-3" aria-hidden="true" />
          <span>{t('preflight.retry')}</span>
        </Button>
      </AlertDescription>
    </Alert>
  );
}
