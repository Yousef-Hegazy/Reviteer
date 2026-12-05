import { useTranslation } from 'react-i18next';
import { useConversionMode } from '@/features/guided-conversion/store/useConversionMode';
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/shared/ui/select';

export function ConversionModeSelect() {
  const { t } = useTranslation();
  const mode = useConversionMode((s) => s.mode);
  const setMode = useConversionMode((s) => s.setMode);

  return (
    <Select value={mode} onValueChange={(value) => {
      if (value === 'simplified' || value === 'advanced') setMode(value);
    }}>
      <SelectTrigger className="min-w-0" aria-label={t('guided.mode')}>
        <SelectValue />
      </SelectTrigger>
      <SelectContent>
        <SelectItem value="simplified">{t('guided.simplified')}</SelectItem>
        <SelectItem value="advanced">{t('guided.advanced')}</SelectItem>
      </SelectContent>
    </Select>
  );
}
