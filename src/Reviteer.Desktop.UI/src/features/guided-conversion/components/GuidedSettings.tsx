import type { TFunction } from 'i18next';
import { GuidedTemplateField } from '@/features/guided-conversion/components/GuidedTemplateField';
import { useConversionMode } from '@/features/guided-conversion/store/useConversionMode';
import { FirmProfileSection } from '@/features/project-import/components/FirmProfileSection';
import { getLocaleDirection, type LocaleCode } from '@/shared/stores/useShellStore';
import { Label } from '@/shared/ui/label';
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/shared/ui/select';

/** Conversion settings behind the composer gear: profile, template, chat language (defaults to the app language). */
export function GuidedSettings({ t, uiLanguage, language, disabled }: {
  t: TFunction; uiLanguage: LocaleCode; language: LocaleCode; disabled: boolean;
}) {
  const languageOverride = useConversionMode((s) => s.language);
  const setLanguage = useConversionMode((s) => s.setLanguage);
  return (
    <div className="space-y-3" dir={getLocaleDirection(uiLanguage)} lang={uiLanguage}>
      <FirmProfileSection />
      <GuidedTemplateField t={t} disabled={disabled} />
      <div className="space-y-2">
        <Label htmlFor="guided-language">{t('guided.language')}</Label>
        <Select value={languageOverride ?? 'app'} dir={getLocaleDirection(language)} onValueChange={(value) => {
          if (value === 'app') setLanguage(null);
          else if (value === 'en' || value === 'ar') setLanguage(value);
        }}>
          <SelectTrigger id="guided-language" className="w-full"><SelectValue /></SelectTrigger>
          <SelectContent>
            <SelectItem value="app">{t('guided.useAppLanguage', { language: uiLanguage === 'en' ? 'English' : 'العربية' })}</SelectItem>
            <SelectItem value="en">English</SelectItem>
            <SelectItem value="ar">العربية</SelectItem>
          </SelectContent>
        </Select>
      </div>
    </div>
  );
}
