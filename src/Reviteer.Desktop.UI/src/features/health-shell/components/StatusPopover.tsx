import { Activity, RefreshCw } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { useEnvironmentHealth } from '@/features/environment-health/api/useEnvironmentHealth';
import { usePingQuery } from '@/features/health-shell/api/usePingQuery';
import { useLaunchRevitMutation, useRevitStatus } from '@/features/health-shell/api/useRevitStatus';
import { useShellStore } from '@/shared/stores/useShellStore';
import { Button } from '@/shared/ui/button';
import { cn } from '@/shared/ui/cn';
import { Popover, PopoverContent, PopoverTrigger } from '@/shared/ui/popover';

type Tone = 'ok' | 'warn' | 'bad' | 'busy';

const DOT: Record<Tone, string> = {
  ok: 'bg-status-green',
  warn: 'bg-status-amber',
  bad: 'bg-status-red',
  busy: 'animate-pulse bg-status-amber',
};

function StatusRow({
  label,
  value,
  tone,
  children,
}: {
  label: string;
  value: string;
  tone: Tone;
  children?: React.ReactNode;
}) {
  return (
    <div className="space-y-1.5">
      <div className="flex items-center justify-between gap-2">
        <span className="font-medium text-foreground">{label}</span>
        <span className="flex items-center gap-1.5 text-muted-foreground">
          <span className={cn('h-2 w-2 shrink-0 rounded-full', DOT[tone])} aria-hidden="true" />
          {value}
        </span>
      </div>
      {children}
    </div>
  );
}

export function StatusPopover() {
  const { t } = useTranslation();
  const setActiveView = useShellStore((s) => s.setActiveView);
  const ping = usePingQuery();
  const revit = useRevitStatus();
  const launchRevit = useLaunchRevitMutation();
  const { health, current } = useEnvironmentHealth();

  const hostOk = !ping.isError && ping.data?.status === 'ok';
  const hostTone: Tone = ping.isFetching ? 'busy' : hostOk ? 'ok' : 'bad';
  const revitChecking = revit.isLoading;
  const revitTone: Tone = revitChecking ? 'busy' : revit.data?.connected ? 'ok' : 'warn';
  const converterChecking = health.isLoading;
  const converterReady = !!current && (current.autoCad || current.oda);
  const converterTone: Tone = converterChecking ? 'busy' : converterReady ? 'ok' : 'warn';
  const overall: Tone = ping.isFetching || revitChecking || converterChecking
    ? 'busy'
    : !hostOk
      ? 'bad'
      : converterReady
        ? 'ok'
        : 'warn';

  return (
    <Popover>
      <PopoverTrigger asChild>
        <Button
          type="button"
          variant="outline"
          size="icon-sm"
          className="relative"
          aria-label={t('app.status')}
        >
          <Activity className="h-4 w-4" aria-hidden="true" />
          <span
            data-testid="status-dot"
            data-tone={overall}
            className={cn(
              'absolute end-0.5 top-0.5 h-2 w-2 rounded-full ring-2 ring-card',
              DOT[overall],
            )}
            aria-hidden="true"
          />
        </Button>
      </PopoverTrigger>
      <PopoverContent align="end" className="w-72 space-y-3 p-3 text-xs">
        <StatusRow
          label={t('status.app')}
          value={
            ping.isFetching
              ? t('app.checking')
              : hostOk
                ? t('app.hostReady')
                : t('app.hostOffline')
          }
          tone={hostTone}
        >
          <div className="flex items-center justify-between gap-2">
            <span className="font-mono text-muted-foreground">
              {ping.data?.version ? `${t('app.version')} ${ping.data.version}` : ''}
            </span>
            <Button
              type="button"
              variant="outline"
              size="xs"
              className="gap-1.5"
              onClick={() => void ping.refetch()}
              disabled={ping.isFetching}
            >
              <RefreshCw
                className={cn('h-3 w-3', ping.isFetching && 'animate-spin')}
                aria-hidden="true"
              />
              {t('app.pingHost')}
            </Button>
          </div>
        </StatusRow>

        <StatusRow
          label={t('status.revit')}
          value={
            revitChecking
              ? t('revit.checking')
              : revit.data?.connected
                ? t('revit.connectedShort')
                : t('revit.notOpenShort')
          }
          tone={revitTone}
        >
          {!revitChecking && !revit.data?.connected && (
            <Button
              type="button"
              variant="outline"
              size="xs"
              className="w-full"
              onClick={() => launchRevit.mutate()}
              disabled={launchRevit.isPending}
            >
              {launchRevit.isPending ? t('revit.opening') : t('revit.open')}
            </Button>
          )}
        </StatusRow>

        <StatusRow
          label={t('status.converter')}
          value={
            converterChecking
              ? t('environmentHealth.checking')
              : converterReady
                ? t('environmentHealth.installed')
                : t('environmentHealth.notInstalled')
          }
          tone={converterTone}
        >
          {!converterChecking && !converterReady && (
            <Button
              type="button"
              variant="outline"
              size="xs"
              className="w-full"
              onClick={() => setActiveView('settings')}
            >
              {t('environmentHealth.installConverter')}
            </Button>
          )}
        </StatusRow>
      </PopoverContent>
    </Popover>
  );
}
