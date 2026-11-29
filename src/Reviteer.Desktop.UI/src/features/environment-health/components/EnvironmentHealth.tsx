import { useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { Settings } from 'lucide-react';
import { photinoBridge } from '@/shared/bridge/photinoBridge';
import type { EnvironmentHealthStatus, EnvironmentInstallSnapshot } from '@/shared/contracts/generated';
import { useShellStore } from '@/shared/stores/useShellStore';
import { Alert, AlertDescription } from '@/shared/ui/alert';
import { Button } from '@/shared/ui/button';
import { Sheet, SheetContent, SheetHeader, SheetTitle, SheetTrigger } from '@/shared/ui/sheet';

export function EnvironmentHealth() {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const locale = useShellStore((s) => s.locale);
  const [dismissed, setDismissed] = useState(false);
  const [started, setStarted] = useState(false);
  const health = useQuery({ queryKey: ['environment-health'], queryFn: () => photinoBridge.invoke<EnvironmentHealthStatus>('environment.status'), retry: false });
  const install = useMutation({ mutationFn: () => photinoBridge.invoke('environment.install'), onSuccess: () => { queryClient.removeQueries({ queryKey: ['environment-install'] }); setStarted(true); } });
  const progress = useQuery({
    queryKey: ['environment-install', started],
    queryFn: () => photinoBridge.invoke<EnvironmentInstallSnapshot>('environment.poll'),
    enabled: started,
    refetchInterval: (query) => query.state.data?.status === 'running' ? 1000 : false,
    retry: false,
  });
  const current = progress.data?.health ?? health.data;
  const running = install.isPending || (started && (!progress.data || progress.data.status === 'running'));
  const failed = install.isError || progress.isError || progress.data?.status === 'failed';
  const tr = (key: string) => t(`environmentHealth.${key}`);
  return (
    <div className="border-b border-border px-4 py-2">
      <div className="flex justify-end">
        <Sheet>
          <SheetTrigger asChild><Button variant="outline" size="sm"><Settings aria-hidden="true" />{tr('settings')}</Button></SheetTrigger>
          <SheetContent side={locale === 'ar' ? 'left' : 'right'}>
            <SheetHeader><SheetTitle>{tr('settings')}</SheetTitle></SheetHeader>
            <div className="space-y-4 px-4 text-start">
              <h2 className="font-semibold">{tr('tools')}</h2>
              {health.isLoading && <p>{tr('checking')}</p>}
              {health.isError && <p>{tr('error')} <Button variant="outline" size="sm" onClick={() => void health.refetch()}>{tr('retry')}</Button></p>}
              {current && <div className="space-y-2">
                {([['AutoCAD', current.autoCad], ['ODA File Converter', current.oda], ['Windows Package Manager', current.winget]] as const).map(([name, available]) => <div key={name} className="flex justify-between gap-3"><span dir="auto">{name}</span><span>{tr(available ? 'installed' : 'notInstalled')}</span></div>)}
              </div>}
              <p className="text-sm text-muted-foreground">{tr('uac')}</p>
              <Button disabled={running || current?.oda} onClick={() => { setStarted(false); install.mutate(); }}>{tr('install')}</Button>
              {running && <p role="status">{tr(progress.data?.progress.includes('bootstrap') ? 'bootstrap' : 'installing')}</p>}
              {failed && <Alert><AlertDescription>{tr('failed')} <a className="underline" href="https://www.opendesign.com/guestfiles/oda_file_converter" target="_blank" rel="noreferrer">{tr('download')}</a></AlertDescription></Alert>}
            </div>
          </SheetContent>
        </Sheet>
      </div>
      {current && !current.autoCad && !current.oda && !dismissed && <Alert className="mt-2"><AlertDescription className="flex items-center justify-between gap-2"><span>{tr('missing')}</span><Button variant="ghost" size="sm" onClick={() => setDismissed(true)}>{tr('dismiss')}</Button></AlertDescription></Alert>}
    </div>
  );
}
