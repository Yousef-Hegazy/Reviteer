import { AlertTriangle } from 'lucide-react';
import { useEffect } from 'react';
import { useTranslation } from 'react-i18next';
import { useLaunchRevitMutation, useRevitStatus } from '@/features/health-shell/api/useRevitStatus';
import { GuidedReview } from '@/features/guided-conversion/components/GuidedReview';
import { GuidedSettings } from '@/features/guided-conversion/components/GuidedSettings';
import { useAddDrawing } from '@/features/project-import/components/AddDrawingButton';
import { useConversionMode } from '@/features/guided-conversion/store/useConversionMode';
import {
  useCadCoordinationQuery,
  useCurrentConversionRequest,
  useValidateConversionMutation,
} from '@/features/project-import/api/useConversionPipeline';
import { CadIntakeSection } from '@/features/project-import/components/CadIntakeSection';
import { ProfileRulesSheet } from '@/features/project-import/components/ProfileRulesSheet';
import { CadFileCoordinationSheet } from '@/features/project-import/components/CadFileCoordinationSheet';
import { CoordinationDecisionCard } from '@/features/project-import/components/CoordinationDecisionCard';
import { BuildProgressSection } from '@/features/project-import/components/BuildProgressSection';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import { usePreflightStore } from '@/features/preflight-exceptions/store/usePreflightStore';
import { getLocaleDirection, useShellStore } from '@/shared/stores/useShellStore';
import { Alert, AlertDescription, AlertTitle } from '@/shared/ui/alert';
import { Button } from '@/shared/ui/button';

export function GuidedConversionPanel() {
  const { i18n } = useTranslation();
  const uiLanguage = useShellStore((s) => s.locale);
  const languageOverride = useConversionMode((s) => s.language);
  const language = languageOverride ?? uiLanguage;
  const t = i18n.getFixedT(language);
  const { addDrawing, fileInput } = useAddDrawing();
  const launchRevit = useLaunchRevitMutation();
  const revit = useRevitStatus(launchRevit.isSuccess ? 1500 : 15000);
  const resetLaunch = launchRevit.reset;
  useEffect(() => {
    if (revit.data?.connected) resetLaunch();
  }, [revit.data?.connected, resetLaunch]);
  const { request, inputKey } = useCurrentConversionRequest();
  const coordination = useCadCoordinationQuery();
  const validate = useValidateConversionMutation();
  const validatedInputKey = useProjectImportStore((s) => s.validatedInputKey);
  const hasValidatedCurrentInputs = Boolean(inputKey && inputKey === validatedInputKey);
  const revision = useProjectImportStore((s) => s.hostPreviewRevision) ?? -1;
  const status = useProjectImportStore((s) => s.jobStatus);
  const files = useProjectImportStore((s) => s.files);
  const setDrawerOpen = usePreflightStore((s) => s.setDrawerOpen);
  const busy = status === 'running' || status === 'validating' || validate.isPending;
  const blocked = revit.isError || revit.data?.connected === false;
  const canValidate = Boolean(request && files.length && !busy);

  async function prepare(): Promise<{ ok: true; revision: number } | { ok: false; error?: string }> {
    if (!request || !canValidate) {
      return { ok: false, error: t('guided.selectProfileOrOutput') };
    }
    if (hasValidatedCurrentInputs && revision >= 0) {
      return { ok: true, revision };
    }
    try {
      const result = await validate.mutateAsync(request);
      const state = useProjectImportStore.getState();
      if (result.valid && state.validatedInputKey === inputKey && state.hostPreviewRevision !== null) {
        return { ok: true, revision: state.hostPreviewRevision };
      }
      return { ok: false, error: result.errors.length ? result.errors.join(' ') : t('guided.prepareFailed') };
    } catch (err) {
      return { ok: false, error: err instanceof Error ? err.message : t('guided.prepareFailed') };
    }
  }

  return (
    <aside className="flex min-h-0 w-full min-w-0 flex-col overflow-hidden border-s border-border bg-card"
      aria-labelledby="guided-title" lang={language} dir={getLocaleDirection(language)}>
      <h2 id="guided-title" className="sr-only">{t('guided.prepare')}</h2>
      <GuidedReview t={t} language={language} connected={!revit.isError && revit.data?.connected === true}
        ready={hasValidatedCurrentInputs && !busy} canPrepare={canValidate} preparing={validate.isPending}
        hasDrawing={files.length > 0} prepare={prepare} revision={revision} onReview={() => setDrawerOpen(true)}
        inputKey={inputKey} onAddDrawing={addDrawing} onOpenRevit={() => launchRevit.mutate()}
        settings={<GuidedSettings t={t} uiLanguage={uiLanguage} language={language} disabled={busy} />}>
        {blocked && (
          <Alert variant="destructive" className="border-status-red-border bg-status-red-bg">
            <AlertTriangle aria-hidden="true" />
            <AlertTitle>{t('guided.disconnected')}</AlertTitle>
            <AlertDescription className="space-y-2">
              <p role="status">{t(launchRevit.isError || launchRevit.data?.launched === false && !launchRevit.data.alreadyRunning
                ? 'guided.launchFailed' : launchRevit.data ? 'guided.waitingForRevit' :
                  revit.data?.state === 'revit_not_installed' ? 'guided.revitMissing' : 'guided.reconnectHelp')}</p>
              <div className="flex flex-wrap gap-2">
                {revit.data?.state !== 'revit_not_installed' && (
                  <Button type="button" size="sm" disabled={launchRevit.isPending} onClick={() => launchRevit.mutate()}>
                    {t(launchRevit.isPending ? 'guided.openingRevit' : 'guided.openRevit')}
                  </Button>
                )}
                <Button type="button" size="sm" variant="outline" disabled={revit.isFetching || launchRevit.isPending}
                  onClick={() => void revit.refetch()}>{t('guided.retryConnection')}</Button>
              </div>
            </AlertDescription>
          </Alert>
        )}
        <div dir={getLocaleDirection(uiLanguage)} lang={uiLanguage} className="space-y-3">
          {files.length === 0 ? (
            <div data-testid="guided-welcome" className="space-y-2 rounded-lg border border-dashed border-border p-4 text-center">
              <p className="text-sm font-medium">{t('guided.welcomeTitle')}</p>
              <p className="text-xs text-muted-foreground">{t('guided.welcomeBody')}</p>
              <Button type="button" size="sm" onClick={addDrawing}>{t('guided.action.addDrawing')}</Button>
            </div>
          ) : (
            <>
              <CadIntakeSection />
              <CoordinationDecisionCard isFetching={coordination.isFetching} />
            </>
          )}
        </div>
        <BuildProgressSection compact onRetry={() => setDrawerOpen(true)} onRetryValidate={() => {
          void prepare();
        }} />
      </GuidedReview>
      {fileInput}
      <ProfileRulesSheet />
      <CadFileCoordinationSheet />
    </aside>
  );
}
