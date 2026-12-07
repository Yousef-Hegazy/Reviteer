import { useTranslation } from 'react-i18next';
import {
  useLaunchRevitMutation,
  useRegisterRevitAddinMutation,
  type RevitAvailabilityStatus,
} from '@/features/health-shell/api/useRevitStatus';
import { isNativeHost } from '@/shared/bridge/photinoBridge';
import { Button } from '@/shared/ui/button';

interface RevitConnectionGuideProps {
  revitInfo: RevitAvailabilityStatus | null | undefined;
  /** Re-checks Revit; resolves true when the add-in is now connected. */
  onRecheck: () => Promise<boolean>;
  onRetry?: () => void;
}

export function RevitConnectionGuide({ revitInfo, onRecheck, onRetry }: RevitConnectionGuideProps) {
  const { t } = useTranslation();
  const launchRevitMutation = useLaunchRevitMutation();
  const registerAddinMutation = useRegisterRevitAddinMutation();
  const revitVersion = revitInfo?.preferredVersion ?? '2027';
  return (
      <div className="min-w-0 space-y-2 rounded-md border bg-card p-3 text-xs">
        {revitInfo?.state === 'addin_not_registered' || revitInfo?.state === 'addin_assembly_missing' ? (
          <>
            <h4 className="font-semibold">{t('revit.guideAddinMissingTitle')}</h4>
            <p className="text-muted-foreground">{t('revit.guideAddinMissingBody', { version: revitVersion })}</p>
          </>
        ) : revitInfo?.state === 'revit_running_addin_unresponsive' ? (
          <>
            <h4 className="font-semibold">{t('revit.guideUnresponsiveTitle')}</h4>
            <p className="text-muted-foreground">{t('revit.guideUnresponsiveBody')}</p>
          </>
        ) : revitInfo?.state === 'revit_not_installed' ? (
          <>
            <h4 className="font-semibold">{t('revit.guideNotInstalledTitle')}</h4>
            <p className="text-muted-foreground">{t('revit.guideNotInstalledBody')}</p>
          </>
        ) : revitInfo?.state === 'revit_not_running' && revitInfo?.addinRegistered ? (
          <>
            <h4 className="font-semibold">{t('revit.guideNotRunningTitle', { version: revitVersion })}</h4>
            <p className="text-muted-foreground">{t('revit.guideNotRunningBody', { version: revitVersion })}</p>
          </>
        ) : (
          <>
            <h4 className="font-semibold">{t('revit.guideTitle')}</h4>
            <ol className="list-decimal space-y-1 ps-4"><li>{t('revit.step1')}</li><li>{t('revit.step2')}</li><li>{t('revit.step3')}</li></ol>
          </>
        )}
        <div className="flex flex-wrap gap-1.5">
          {isNativeHost() && (revitInfo?.state === 'revit_not_running' && revitInfo?.addinRegistered) && (
            <Button
              type="button"
              size="xs"
              disabled={launchRevitMutation.isPending}
              onClick={() => launchRevitMutation.mutate()}
            >
              {launchRevitMutation.isPending
                ? t('revit.launchingRevit')
                : t('revit.launchRevit', { version: revitVersion })}
            </Button>
          )}
          {isNativeHost() && (revitInfo?.state === 'addin_not_registered' || revitInfo?.state === 'addin_assembly_missing') && !revitInfo?.revitRunning && (
            <Button
              type="button"
              size="xs"
              disabled={registerAddinMutation.isPending}
              onClick={() => registerAddinMutation.mutate()}
            >
              {registerAddinMutation.isPending
                ? t('revit.registeringAddin')
                : t('revit.registerAddin')}
            </Button>
          )}
          <Button type="button" size="xs" variant="outline" onClick={() => { void onRecheck().then((connected) => { if (connected) onRetry?.(); }); }}>{t('revit.retry')}</Button>
        </div>
        {(launchRevitMutation.isError || registerAddinMutation.isError) && (
          <p className="text-xs text-status-red">
            {(launchRevitMutation.error ?? registerAddinMutation.error) instanceof Error
              ? (launchRevitMutation.error ?? registerAddinMutation.error)?.message
              : ''}
          </p>
        )}
        <details><summary>{t('revit.troubleshooting')}</summary><code className="break-all">scripts/register-revit-dev.ps1 -Register -RevitVersion {revitVersion}</code></details>
      </div>
  );
}
