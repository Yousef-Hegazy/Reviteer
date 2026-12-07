import { Check, Globe } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { type LocaleCode, useShellStore } from '@/shared/stores/useShellStore';
import { Badge } from '@/shared/ui/badge';
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/shared/ui/card';
import { cn } from '@/shared/ui/cn';
import { Label } from '@/shared/ui/label';
import { RadioGroup, RadioGroupItem } from '@/shared/ui/radio-group';
import { Separator } from '@/shared/ui/separator';
import { Switch } from '@/shared/ui/switch';

export function LanguageSettingsCard() {
  const { t } = useTranslation();
  const locale = useShellStore((s) => s.locale);
  const arabicCadNormalization = useShellStore((s) => s.arabicCadNormalization);
  const setLocale = useShellStore((s) => s.setLocale);
  const setArabicCadNormalization = useShellStore((s) => s.setArabicCadNormalization);

  const handleLocaleChange = (nextLocale: string) => {
    if (nextLocale !== 'en' && nextLocale !== 'ar') return;
    setLocale(nextLocale as LocaleCode);
  };

  return (
  <Card>
    <CardHeader className="space-y-2">
      <div className="flex flex-wrap items-start justify-between gap-2">
        <div className="flex items-start gap-3">
          <div className="flex h-9 w-9 shrink-0 items-center justify-center rounded-md bg-accent text-accent-foreground">
            <Globe className="h-4 w-4" aria-hidden="true" />
          </div>
          <div className="space-y-0.5">
            <CardTitle className="text-base">{t('settings.languageCard.title')}</CardTitle>
            <CardDescription>{t('settings.languageCard.subtitle')}</CardDescription>
          </div>
        </div>
        <Badge
          variant="outline"
          className="border-status-green-border bg-status-green-bg text-status-green"
        >
          <Check className="me-1 h-3 w-3" aria-hidden="true" />
          {t('settings.languageCard.translatedBadge')}
        </Badge>
      </div>
    </CardHeader>

    <CardContent className="space-y-5">
      <div className="space-y-2.5">
        <div className="flex items-center justify-between gap-2">
          <Label className="text-xs font-semibold text-foreground">
            {t('settings.languageCard.primaryLabel')}
          </Label>
          <span className="font-mono text-xs text-muted-foreground">
            {t('settings.languageCard.activeLocale', { locale })}
          </span>
        </div>

        <RadioGroup
          value={locale}
          onValueChange={handleLocaleChange}
          className="grid grid-cols-1 gap-3 sm:grid-cols-2"
        >
          <label
            htmlFor="locale-en"
            className={cn(
              'flex cursor-pointer items-start justify-between gap-3 rounded-lg border p-3.5 transition-colors',
              locale === 'en'
                ? 'border-primary bg-accent/40'
                : 'border-border bg-card hover:bg-muted/50',
            )}
          >
            <div className="space-y-1">
              <span className="block text-sm font-medium text-foreground">
                {t('settings.languageCard.enTitle')}
              </span>
              <span className="block text-xs text-muted-foreground">
                {t('settings.languageCard.enSubtitle')}
              </span>
            </div>
            <RadioGroupItem value="en" id="locale-en" />
          </label>

          <label
            htmlFor="locale-ar"
            className={cn(
              'flex cursor-pointer items-start justify-between gap-3 rounded-lg border p-3.5 transition-colors',
              locale === 'ar'
                ? 'border-primary bg-accent/40'
                : 'border-border bg-card hover:bg-muted/50',
            )}
          >
            <div className="space-y-1">
              <div className="flex items-center gap-1.5">
                <span className="text-sm font-medium text-foreground">
                  {t('settings.languageCard.arTitle')}
                </span>
                <Badge variant="secondary" className="text-xs">
                  {t('settings.languageCard.ksaBadge')}
                </Badge>
              </div>
              <span className="block text-xs text-muted-foreground">
                {t('settings.languageCard.arSubtitle')}
              </span>
            </div>
            <RadioGroupItem value="ar" id="locale-ar" />
          </label>
        </RadioGroup>
      </div>

      <Separator />

      <div className="flex items-start justify-between gap-4">
        <div className="space-y-1.5">
          <Label
            htmlFor="arabic-cad-normalization"
            className="text-sm font-medium text-foreground"
          >
            {t('settings.languageCard.normalizationTitle')}
          </Label>
          <p className="text-xs leading-relaxed text-muted-foreground">
            {t('settings.languageCard.normalizationDesc')}
          </p>
          <div className="flex flex-wrap gap-1.5 pt-1">
            <Badge
              variant="outline"
              className="border-status-green-border bg-status-green-bg text-status-green"
            >
              {t('settings.languageCard.pillReverse')}
            </Badge>
            <Badge
              variant="outline"
              className="border-status-green-border bg-status-green-bg text-status-green"
            >
              {t('settings.languageCard.pillLigature')}
            </Badge>
            <Badge variant="secondary" className="font-mono">
              {t('settings.languageCard.pillEncoding')}
            </Badge>
          </div>
        </div>
        <Switch
          id="arabic-cad-normalization"
          checked={arabicCadNormalization}
          onCheckedChange={setArabicCadNormalization}
          aria-label={t('settings.languageCard.normalizationTitle')}
        />
      </div>

      <Separator />

      <div className="space-y-2">
        <div className="flex items-center justify-between gap-2 text-xs">
          <span className="font-medium text-foreground">
            {t('settings.languageCard.previewHeading')}
          </span>
          <span className="font-mono text-muted-foreground">
            {t('settings.languageCard.previewPrecision')}
          </span>
        </div>
        <div className="divide-y divide-border rounded-md border border-border bg-muted/40">
          <div dir="ltr" className="flex items-center justify-between gap-3 px-3 py-2 text-xs">
            <div className="flex items-center gap-2">
              <span className="h-2 w-2 shrink-0 rounded-full bg-status-green" aria-hidden="true" />
              <span className="font-mono font-medium text-muted-foreground">
                {t('settings.languageCard.previewLtrTag')}
              </span>
              <span className="text-foreground">
                {t('settings.languageCard.previewLtrSample')}
              </span>
            </div>
            <span className="font-mono tabular-nums text-foreground">
              {t('settings.languageCard.previewDimension')}
            </span>
          </div>
          <div dir="rtl" className="flex items-center justify-between gap-3 px-3 py-2 text-xs">
            <div className="flex items-center gap-2">
              <span className="h-2 w-2 shrink-0 rounded-full bg-status-amber" aria-hidden="true" />
              <span className="font-mono font-medium text-muted-foreground">
                {t('settings.languageCard.previewRtlTag')}
              </span>
              <span className="text-foreground">
                {t('settings.languageCard.previewRtlSample')}
              </span>
            </div>
            <span className="font-mono tabular-nums text-foreground">
              {t('settings.languageCard.previewDimension')}
            </span>
          </div>
        </div>
      </div>
    </CardContent>
  </Card>
  );
}
