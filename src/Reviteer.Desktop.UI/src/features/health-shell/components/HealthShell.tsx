import { Activity, Box, Globe, Moon, Square, Sun } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { useShellStore } from '@/shared/stores/useShellStore';
import { Badge } from '@/shared/ui/badge';
import { Button } from '@/shared/ui/button';
import { Card } from '@/shared/ui/card';
import { usePingQuery } from '@/features/health-shell/api/usePingQuery';

export function HealthShell() {
  const { t, i18n } = useTranslation();
  const theme = useShellStore((s) => s.theme);
  const locale = useShellStore((s) => s.locale);
  const cameraMode = useShellStore((s) => s.cameraMode);
  const setTheme = useShellStore((s) => s.setTheme);
  const setLocale = useShellStore((s) => s.setLocale);
  const setCameraMode = useShellStore((s) => s.setCameraMode);

  const { data, isFetching, refetch } = usePingQuery();

  const toggleTheme = () => {
    const nextTheme = theme === 'dark' ? 'light' : 'dark';
    setTheme(nextTheme);
  };

  const toggleLocale = () => {
    const nextLocale = locale === 'en' ? 'ar' : 'en';
    setLocale(nextLocale);
    void i18n.changeLanguage(nextLocale);
  };

  return (
    <header className="flex flex-wrap items-center justify-between gap-4 border-b border-border bg-surface-elevated px-6 py-3">
      <div className="flex items-center gap-3">
        <div className="flex h-9 w-9 items-center justify-center rounded-md bg-primary font-semibold text-primary-foreground">
          R
        </div>
        <div>
          <h1 className="text-base font-semibold text-ink">{t('app.title')}</h1>
          <p className="text-xs text-ink-muted">{t('app.subtitle')}</p>
        </div>
      </div>

      <div className="flex flex-wrap items-center gap-2">
        <Card className="flex flex-row items-center gap-2 px-3 py-1.5 shadow-none">
          <Activity className="h-4 w-4 text-status-green" />
          <span className="text-xs text-ink-muted">{t('app.status')}:</span>
          <Badge variant="secondary" className="text-xs font-medium">
            {isFetching ? t('app.checking') : (data?.status ?? 'offline')}
          </Badge>
          {data?.version && (
            <span className="text-xs text-ink-muted">({data.version})</span>
          )}
        </Card>

        <Button
          variant="outline"
          size="sm"
          onClick={() => void refetch()}
          disabled={isFetching}
        >
          {t('app.pingHost')}
        </Button>

        <Button
          variant="outline"
          size="sm"
          onClick={() => setCameraMode(cameraMode === '3d' ? '2d' : '3d')}
          aria-label={t('app.camera')}
        >
          {cameraMode === '3d' ? <Box className="h-4 w-4" /> : <Square className="h-4 w-4" />}
          <span>{cameraMode === '3d' ? t('app.mode3d') : t('app.mode2d')}</span>
        </Button>

        <Button
          variant="outline"
          size="sm"
          onClick={toggleTheme}
          aria-label={t('app.theme')}
        >
          {theme === 'dark' ? <Sun className="h-4 w-4" /> : <Moon className="h-4 w-4" />}
          <span className="capitalize">{theme}</span>
        </Button>

        <Button
          variant="outline"
          size="sm"
          onClick={toggleLocale}
          aria-label={t('app.language')}
        >
          <Globe className="h-4 w-4" />
          <span>{locale.toUpperCase()}</span>
        </Button>
      </div>
    </header>
  );
}
