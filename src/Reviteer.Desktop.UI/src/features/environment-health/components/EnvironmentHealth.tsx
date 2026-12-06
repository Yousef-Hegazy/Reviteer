import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useEnvironmentHealth } from '@/features/environment-health/api/useEnvironmentHealth';
import { useConverterBannerStore } from '@/features/environment-health/store/useConverterBannerStore';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import { useShellStore } from '@/shared/stores/useShellStore';
import { Alert, AlertDescription } from '@/shared/ui/alert';
import { Badge } from '@/shared/ui/badge';
import { Button } from '@/shared/ui/button';
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/shared/ui/card';
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from '@/shared/ui/dialog';

export function EnvironmentHealthAlert() {
  const { t } = useTranslation();
  const dismissed = useConverterBannerStore((s) => s.dismissed);
  const dismiss = useConverterBannerStore((s) => s.dismiss);
  const needsDwg = useProjectImportStore((s) => s.files.some((f) => f.kind === 'dwg'));
  const setActiveView = useShellStore((s) => s.setActiveView);
  const { current } = useEnvironmentHealth();

  if (!current || current.autoCad || current.oda || dismissed || !needsDwg) {
    return null;
  }

  return (
    <div className="shrink-0 border-b border-border bg-card px-4 py-2">
      <Alert>
        <AlertDescription className="flex items-center justify-between gap-2">
          <span>{t('environmentHealth.missing')}</span>
          <span className="flex shrink-0 items-center gap-1">
            <Button type="button" size="sm" onClick={() => setActiveView('settings')}>
              {t('environmentHealth.installConverter')}
            </Button>
            <Button type="button" variant="ghost" size="sm" onClick={dismiss}>
              {t('environmentHealth.dismiss')}
            </Button>
          </span>
        </AlertDescription>
      </Alert>
    </div>
  );
}

export function EnvironmentHealthSettings() {
  const { t } = useTranslation();
  const { health, progress, current, running, failed, startInstall } = useEnvironmentHealth();
  const tr = (key: string) => t(`environmentHealth.${key}`);
  const [confirming, setConfirming] = useState(false);

  return (
    <div className="w-full space-y-6 text-start">
      <Card>
        <CardHeader>
          <CardTitle>{tr('settings')}</CardTitle>
          <CardDescription>{tr('tools')}</CardDescription>
        </CardHeader>
        <CardContent className="space-y-4">
          {health.isLoading && <p className="text-sm text-muted-foreground">{tr('checking')}</p>}
          {health.isError && (
            <div className="flex items-center justify-between gap-3 text-sm text-destructive">
              <span>{tr('error')}</span>
              <Button type="button" variant="outline" size="sm" onClick={() => void health.refetch()}>
                {tr('retry')}
              </Button>
            </div>
          )}
          {current && (
            <div className="divide-y divide-border rounded-md border border-border">
              {(
                [
                  ['AutoCAD', current.autoCad],
                  ['ODA File Converter', current.oda],
                  ['Windows Package Manager', current.winget],
                ] as const
              ).map(([name, available]) => (
                <div key={name} className="flex items-center justify-between gap-3 px-4 py-2.5 text-sm">
                  <span dir="auto" className="font-medium text-foreground">
                    {name}
                  </span>
                  <Badge
                    variant="outline"
                    className={
                      available
                        ? 'border-status-green-border bg-status-green-bg text-status-green'
                        : 'border-border bg-muted text-muted-foreground'
                    }
                  >
                    {tr(available ? 'installed' : 'notInstalled')}
                  </Badge>
                </div>
              ))}
            </div>
          )}
          <p className="text-sm text-muted-foreground">{tr('uac')}</p>
          <Button type="button" disabled={running || current?.oda} onClick={() => setConfirming(true)}>
            {tr('install')}
          </Button>
          <Dialog open={confirming} onOpenChange={setConfirming}>
            <DialogContent>
              <DialogHeader>
                <DialogTitle>{tr('consentTitle')}</DialogTitle>
                <DialogDescription>{tr('consentBody')}</DialogDescription>
              </DialogHeader>
              <a
                className="text-sm underline"
                href="https://www.opendesign.com/guestfiles/oda_file_converter"
                target="_blank"
                rel="noreferrer"
              >
                {tr('licenseLink')}
              </a>
              <DialogFooter>
                <Button type="button" variant="ghost" onClick={() => setConfirming(false)}>
                  {tr('consentCancel')}
                </Button>
                <Button
                  type="button"
                  onClick={() => {
                    setConfirming(false);
                    startInstall();
                  }}
                >
                  {tr('consentAccept')}
                </Button>
              </DialogFooter>
            </DialogContent>
          </Dialog>
          {running && (
            <p role="status" className="text-sm text-muted-foreground">
              {tr(progress.data?.progress.includes('bootstrap') ? 'bootstrap' : 'installing')}
            </p>
          )}
          {failed && (
            <Alert>
              <AlertDescription>
                {tr('failed')}{' '}
                <a
                  className="underline"
                  href="https://www.opendesign.com/guestfiles/oda_file_converter"
                  target="_blank"
                  rel="noreferrer"
                >
                  {tr('download')}
                </a>
              </AlertDescription>
            </Alert>
          )}
        </CardContent>
      </Card>
    </div>
  );
}
