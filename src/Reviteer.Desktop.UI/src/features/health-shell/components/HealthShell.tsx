import { useTranslation } from 'react-i18next';
import { ConversionModeSelect } from '@/features/guided-conversion/components/ConversionModeSelect';
import { AccountMenu } from '@/features/health-shell/components/AccountMenu';
import { StatusPopover } from '@/features/health-shell/components/StatusPopover';
import { type ShellView, useShellStore } from '@/shared/stores/useShellStore';
import { Button } from '@/shared/ui/button';
import { cn } from '@/shared/ui/cn';

const NAV_VIEWS: readonly ShellView[] = ['workspace', 'standards', 'reports', 'settings'];

export function HealthShell() {
  const { t } = useTranslation();
  const activeView = useShellStore((s) => s.activeView);
  const setActiveView = useShellStore((s) => s.setActiveView);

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
        <StatusPopover />
        <AccountMenu />
      </div>
    </header>
  );
}
