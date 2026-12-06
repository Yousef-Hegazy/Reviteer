import { Check, Download, Globe, ShieldCheck, SunMoon } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { toast } from 'sonner';
import { AiTraceNotice } from '@/features/settings/components/AiTraceNotice';
import { EnvironmentHealthSettings } from '@/features/environment-health/components/EnvironmentHealth';
import { type LocaleCode, useShellStore } from '@/shared/stores/useShellStore';
import { type ThemeMode } from '@/shared/theme/applyTheme';
import { Alert, AlertDescription, AlertTitle } from '@/shared/ui/alert';
import { Badge } from '@/shared/ui/badge';
import { Button } from '@/shared/ui/button';
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/shared/ui/card';
import { cn } from '@/shared/ui/cn';
import { Label } from '@/shared/ui/label';
import { RadioGroup, RadioGroupItem } from '@/shared/ui/radio-group';
import { Separator } from '@/shared/ui/separator';
import { Switch } from '@/shared/ui/switch';

const THEME_OPTIONS: readonly {
  mode: ThemeMode;
  titleKey: string;
  descKey: string;
  previewClass: string;
}[] = [
  {
    mode: 'light',
    titleKey: 'settings.themeCard.lightTitle',
    descKey: 'settings.themeCard.lightDesc',
    previewClass: 'bg-background border-border',
  },
  {
    mode: 'dark',
    titleKey: 'settings.themeCard.darkTitle',
    descKey: 'settings.themeCard.darkDesc',
    previewClass: 'bg-foreground border-border',
  },
  {
    mode: 'system',
    titleKey: 'settings.themeCard.systemTitle',
    descKey: 'settings.themeCard.systemDesc',
    previewClass: 'bg-muted border-border',
  },
];

const READINESS_SLICES = ['shell', 'import', 'viewport', 'exceptions'] as const;

export function SettingsView() {
  const { t } = useTranslation();
  const locale = useShellStore((s) => s.locale);
  const theme = useShellStore((s) => s.theme);
  const arabicCadNormalization = useShellStore((s) => s.arabicCadNormalization);
  const highContrastGrid = useShellStore((s) => s.highContrastGrid);
  const setLocale = useShellStore((s) => s.setLocale);
  const setTheme = useShellStore((s) => s.setTheme);
  const setArabicCadNormalization = useShellStore((s) => s.setArabicCadNormalization);
  const setHighContrastGrid = useShellStore((s) => s.setHighContrastGrid);

  const handleLocaleChange = (nextLocale: string) => {
    if (nextLocale !== 'en' && nextLocale !== 'ar') return;
    setLocale(nextLocale as LocaleCode);
  };

  const handleExportConfig = () => {
    const payload = {
      locale,
      theme,
      arabicCadNormalization,
      highContrastGrid,
      exportedAtUtc: new Date().toISOString(),
    };
    const blob = new Blob([JSON.stringify(payload, null, 2)], { type: 'application/json' });
    const url = URL.createObjectURL(blob);
    const anchor = document.createElement('a');
    anchor.href = url;
    anchor.download = 'reviteer-settings.json';
    anchor.click();
    URL.revokeObjectURL(url);
    toast.success(t('settings.exportedToast'));
  };

  return (
    <div className="mx-auto w-full max-w-6xl space-y-6 text-start">
      <div className="flex flex-wrap items-start justify-between gap-4">
        <div className="space-y-1">
          <div className="flex flex-wrap items-center gap-2.5">
            <h2 className="text-xl font-semibold tracking-tight text-foreground">
              {t('settings.title')}
            </h2>
            <Badge
              variant="outline"
              className="border-status-green-border bg-status-green-bg text-status-green"
            >
              {t('settings.badge')}
            </Badge>
          </div>
          <p className="text-sm text-muted-foreground">{t('settings.subtitle')}</p>
        </div>
        <Button type="button" variant="outline" size="sm" onClick={handleExportConfig}>
          <Download className="me-2 h-4 w-4" aria-hidden="true" />
          {t('settings.exportConfig')}
        </Button>
      </div>

      <div className="grid grid-cols-1 gap-6 lg:grid-cols-2">
        <div className="space-y-6">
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

          <Card>
            <CardHeader className="space-y-2">
              <div className="flex flex-wrap items-start justify-between gap-2">
                <div className="flex items-start gap-3">
                  <div className="flex h-9 w-9 shrink-0 items-center justify-center rounded-md bg-accent text-accent-foreground">
                    <SunMoon className="h-4 w-4" aria-hidden="true" />
                  </div>
                  <div className="space-y-0.5">
                    <CardTitle className="text-base">{t('settings.themeCard.title')}</CardTitle>
                    <CardDescription>{t('settings.themeCard.subtitle')}</CardDescription>
                  </div>
                </div>
                <Badge variant="outline" className="font-mono">
                  {t('settings.themeCard.contrastBadge')}
                </Badge>
              </div>
            </CardHeader>

            <CardContent className="space-y-4">
              <div
                role="radiogroup"
                aria-label={t('settings.themeCard.title')}
                className="grid grid-cols-1 gap-3 sm:grid-cols-3"
              >
                {THEME_OPTIONS.map((option) => {
                  const isActive = theme === option.mode;
                  return (
                    <button
                      key={option.mode}
                      type="button"
                      role="radio"
                      aria-checked={isActive}
                      onClick={() => setTheme(option.mode)}
                      className={cn(
                        'flex flex-col items-start gap-2 rounded-lg border p-3 text-start transition-colors',
                        isActive
                          ? 'border-primary bg-accent/40'
                          : 'border-border bg-card hover:bg-muted/50',
                      )}
                    >
                      <div className="flex w-full items-center justify-between gap-2">
                        <span className="text-xs font-semibold text-foreground">
                          {t(option.titleKey)}
                        </span>
                        {isActive && (
                          <Badge variant="default" className="text-xs">
                            {t('settings.themeCard.activeTag')}
                          </Badge>
                        )}
                      </div>
                      <div
                        className={cn(
                          'h-8 w-full rounded border',
                          option.previewClass,
                        )}
                        aria-hidden="true"
                      />
                      <span className="text-xs text-muted-foreground">{t(option.descKey)}</span>
                    </button>
                  );
                })}
              </div>

              <Separator />

              <div className="flex items-start justify-between gap-4">
                <div className="space-y-1">
                  <Label
                    htmlFor="high-contrast-grid"
                    className="text-sm font-medium text-foreground"
                  >
                    {t('settings.themeCard.highContrastTitle')}
                  </Label>
                  <p className="text-xs text-muted-foreground">
                    {t('settings.themeCard.highContrastDesc')}
                  </p>
                </div>
                <Switch
                  id="high-contrast-grid"
                  checked={highContrastGrid}
                  onCheckedChange={setHighContrastGrid}
                  aria-label={t('settings.themeCard.highContrastTitle')}
                />
              </div>
            </CardContent>
          </Card>
        </div>

        <div className="space-y-6">
          <EnvironmentHealthSettings />
          <AiTraceNotice />

          <Alert>
            <ShieldCheck className="h-4 w-4" aria-hidden="true" />
            <AlertTitle>{t('settings.privacy.title')}</AlertTitle>
            <AlertDescription>{t('settings.privacy.description')}</AlertDescription>
          </Alert>

          <Card>
            <CardHeader className="space-y-1">
              <div className="flex items-center justify-between gap-2">
                <CardTitle className="text-base">{t('settings.readiness.title')}</CardTitle>
                <span className="font-mono text-xs font-medium text-status-green">
                  {t('settings.readiness.summary')}
                </span>
              </div>
              <CardDescription>{t('settings.readiness.subtitle')}</CardDescription>
            </CardHeader>
            <CardContent className="divide-y divide-border p-0">
              {READINESS_SLICES.map((sliceKey) => (
                <div
                  key={sliceKey}
                  className="flex items-center justify-between gap-3 px-6 py-3"
                >
                  <div className="flex items-start gap-2.5">
                    <span
                      className="mt-1.5 h-2 w-2 shrink-0 rounded-full bg-status-green"
                      aria-hidden="true"
                    />
                    <div className="space-y-0.5">
                      <p className="text-sm font-medium text-foreground">
                        {t(`settings.readiness.slices.${sliceKey}`)}
                      </p>
                      <p className="text-xs text-muted-foreground">
                        {t(`settings.readiness.slices.${sliceKey}Detail`)}
                      </p>
                    </div>
                  </div>
                  <Badge
                    variant="outline"
                    className="border-status-green-border bg-status-green-bg text-status-green"
                  >
                    {t('settings.readiness.verified')}
                  </Badge>
                </div>
              ))}
            </CardContent>
          </Card>
        </div>
      </div>
    </div>
  );
}
