import { FileClock } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { useAiTraceStatus } from '@/features/settings/api/useAiTraceStatus';
import { Alert, AlertDescription, AlertTitle } from '@/shared/ui/alert';

/** Shown only while local AI-response capture is enabled, so drawing text on disk is never a surprise. */
export function AiTraceNotice() {
  const { t } = useTranslation();
  const status = useAiTraceStatus();
  if (status.data?.enabled !== true) return null;

  return (
    <Alert>
      <FileClock className="h-4 w-4" aria-hidden="true" />
      <AlertTitle>{t('settings.aiTrace.title')}</AlertTitle>
      <AlertDescription>{t('settings.aiTrace.description')}</AlertDescription>
    </Alert>
  );
}
