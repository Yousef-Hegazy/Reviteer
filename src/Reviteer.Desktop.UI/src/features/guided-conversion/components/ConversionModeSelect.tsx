import { useTranslation } from 'react-i18next';
import {
  type ConversionMode,
  useConversionMode,
} from '@/features/guided-conversion/store/useConversionMode';
import { Tabs, TabsList, TabsTrigger } from '@/shared/ui/tabs';

const MODES: readonly { value: ConversionMode; label: string; description: string }[] = [
  { value: 'simplified', label: 'guided.modeGuided', description: 'guided.modeGuidedDesc' },
  { value: 'advanced', label: 'guided.advanced', description: 'guided.modeAdvancedDesc' },
];

/** Segmented Guided / Advanced switch with a one-line description per mode. */
export function ConversionModeSelect() {
  const { t } = useTranslation();
  const mode = useConversionMode((s) => s.mode);
  const setMode = useConversionMode((s) => s.setMode);

  return (
    <Tabs
      value={mode}
      onValueChange={(value) => {
        if (value === 'simplified' || value === 'advanced') setMode(value);
      }}
    >
      <TabsList aria-label={t('guided.mode')} className="h-auto">
        {MODES.map((item) => (
          <TabsTrigger
            key={item.value}
            value={item.value}
            title={t(item.description)}
            className="flex-col items-start gap-0 px-3 py-1 text-xs"
          >
            <span>{t(item.label)}</span>
            <span className="hidden text-[10px] font-normal text-muted-foreground xl:block">
              {t(item.description)}
            </span>
          </TabsTrigger>
        ))}
      </TabsList>
    </Tabs>
  );
}
