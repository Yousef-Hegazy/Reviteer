import { Download, ShieldCheck } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { toast } from 'sonner';
import { LanguageSettingsCard } from '@/features/settings/components/LanguageSettingsCard';
import { ThemeSettingsCard } from '@/features/settings/components/ThemeSettingsCard';
import { AiTraceNotice } from '@/features/settings/components/AiTraceNotice';
import { EnvironmentHealthSettings } from '@/features/environment-health/components/EnvironmentHealth';
import { useShellStore } from '@/shared/stores/useShellStore';
import { Alert, AlertDescription, AlertTitle } from '@/shared/ui/alert';
import { Badge } from '@/shared/ui/badge';
import { Button } from '@/shared/ui/button';
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/shared/ui/card';

const READINESS_SLICES = ['shell', 'import', 'viewport', 'exceptions'] as const;

export function SettingsView() {
  const { t } = useTranslation();
  const locale = useShellStore((s) => s.locale);
  const theme = useShellStore((s) => s.theme);
  const arabicCadNormalization = useShellStore((s) => s.arabicCadNormalization);
  const highContrastGrid = useShellStore((s) => s.highContrastGrid);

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
          <LanguageSettingsCard />

          <ThemeSettingsCard />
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
