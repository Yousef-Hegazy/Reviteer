import { Moon, RefreshCw, Sun, User } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { useAccountSheetStore } from '@/features/account/api/useAccountSession';
import { ConversionModeSelect } from '@/features/guided-conversion/components/ConversionModeSelect';
import { usePingQuery } from '@/features/health-shell/api/usePingQuery';
import { useRevitStatus } from '@/features/health-shell/api/useRevitStatus';
import { type LocaleCode, type ShellView, useShellStore } from '@/shared/stores/useShellStore';
import { resolveEffectiveTheme } from '@/shared/theme/applyTheme';
import { Badge } from '@/shared/ui/badge';
import { Button } from '@/shared/ui/button';
import { cn } from '@/shared/ui/cn';
import { Popover, PopoverContent, PopoverTrigger } from '@/shared/ui/popover';

const NAV_VIEWS: readonly ShellView[] = ['workspace', 'standards', 'reports', 'settings'];
const LOCALES: readonly LocaleCode[] = ['en', 'ar'];

export function HealthShell() {
  const { t } = useTranslation();
  const theme = useShellStore((s) => s.theme);
  const locale = useShellStore((s) => s.locale);
  const activeView = useShellStore((s) => s.activeView);
  const setTheme = useShellStore((s) => s.setTheme);
  const setLocale = useShellStore((s) => s.setLocale);
  const setActiveView = useShellStore((s) => s.setActiveView);
  const setAccountOpen = useAccountSheetStore((s) => s.setOpen);

  const { data, isFetching, isError, refetch } = usePingQuery();
  const revit = useRevitStatus();

  const isDark = resolveEffectiveTheme(theme) === 'dark';

  const isConnected = !isError && data?.status === 'ok';

  const toggleTheme = () => {
    setTheme(isDark ? 'light' : 'dark');
  };

  const handleLocaleChange = (nextLocale: LocaleCode) => {
    if (nextLocale === locale) return;
    setLocale(nextLocale);
  };

  return (
    <header className="flex h-14 shrink-0 items-center justify-between gap-4 border-b border-border bg-card px-6">
      <div className="flex items-center gap-6">
        <div className="flex items-center gap-2.5">
          <div className="flex h-8 w-8 shrink-0 items-center justify-center rounded-md bg-primary text-sm font-semibold text-primary-foreground">
            R
          </div>
          <div className="flex flex-col">
            <h1 className="text-sm font-semibold leading-tight tracking-tight text-foreground">
              {t('app.title')}
            </h1>
            <p className="hidden text-[11px] leading-tight text-muted-foreground sm:block">
              {t('app.subtitle')}
            </p>
          </div>
        </div>

        <nav aria-label={t('app.navLabel')} className="flex items-center gap-1">
          {NAV_VIEWS.map((view) => {
            const isActive = activeView === view;
            return (
              <Button
                key={view}
                type="button"
                variant={isActive ? 'default' : 'ghost'}
                size="sm"
                aria-current={isActive ? 'page' : undefined}
                onClick={() => setActiveView(view)}
                className={cn(
                  'h-7 rounded-sm px-3.5 text-xs font-medium',
                  !isActive && 'text-muted-foreground hover:text-foreground',
                )}
              >
                {t(`nav.${view}`)}
              </Button>
            );
          })}
        </nav>
      </div>

      <div className="flex items-center gap-2">
        {activeView === 'workspace' && <ConversionModeSelect />}
        <Popover>
          <PopoverTrigger asChild>
            <Button
              type="button"
              variant="outline"
              size="sm"
              className="h-8 gap-2 px-2.5 text-xs font-medium"
              aria-label={t('app.status')}
            >
              <span
                className={cn(
                  'h-2 w-2 shrink-0 rounded-full',
                  isFetching
                    ? 'animate-pulse bg-status-amber'
                    : isConnected
                      ? 'bg-status-green'
                      : 'bg-status-red',
                )}
                aria-hidden="true"
              />
              <span className="hidden sm:inline">
                {isFetching
                  ? t('app.checking')
                  : isConnected
                    ? t('app.hostReady')
                    : t('app.hostOffline')}
              </span>
            </Button>
          </PopoverTrigger>
          <PopoverContent align="end" className="w-60 space-y-2.5 p-3 text-xs">
            <div className="flex items-center justify-between gap-2">
              <span className="text-muted-foreground">{t('app.status')}</span>
              <Badge variant="secondary" className="font-mono text-[11px]">
                {isFetching ? t('app.checking') : (data?.status ?? 'offline')}
              </Badge>
            </div>
            {data?.version && (
              <div className="flex items-center justify-between gap-2">
                <span className="text-muted-foreground">{t('app.version')}</span>
                <span className="font-mono text-foreground">{data.version}</span>
              </div>
            )}
            <Button
              type="button"
              variant="outline"
              size="sm"
              className="w-full gap-1.5"
              onClick={() => void refetch()}
              disabled={isFetching}
            >
              <RefreshCw className={cn('h-3.5 w-3.5', isFetching && 'animate-spin')} aria-hidden="true" />
              <span>{t('app.pingHost')}</span>
            </Button>
          </PopoverContent>
        </Popover>

        <Badge variant="outline">{revit.data?.connected ? t('revit.connected') : t('revit.notOpen')}</Badge>
        <div
          role="group"
          aria-label={t('app.language')}
          className="flex items-center gap-0.5 rounded-sm border border-border bg-muted p-0.5"
        >
          {LOCALES.map((code) => {
            const isSelected = locale === code;
            return (
              <Button
                key={code}
                type="button"
                variant="ghost"
                size="xs"
                aria-pressed={isSelected}
                onClick={() => handleLocaleChange(code)}
                className={cn(
                  'h-6 rounded-[2px] px-2 text-xs font-medium uppercase',
                  isSelected
                    ? 'bg-card text-foreground shadow-2xs hover:bg-card'
                    : 'text-muted-foreground hover:text-foreground',
                )}
              >
                {code}
              </Button>
            );
          })}
        </div>

        <Button
          type="button"
          variant="outline"
          size="icon-sm"
          onClick={toggleTheme}
          aria-label={t('app.theme')}
        >
          {isDark ? (
            <Sun className="h-4 w-4" aria-hidden="true" />
          ) : (
            <Moon className="h-4 w-4" aria-hidden="true" />
          )}
        </Button>

        <Button
          type="button"
          variant="default"
          size="icon-sm"
          className="rounded-xl"
          onClick={() => setAccountOpen(true)}
          aria-label={t('app.accountSettings')}
        >
          <User className="h-3.5 w-3.5" aria-hidden="true" />
        </Button>
      </div>
    </header>
  );
}
