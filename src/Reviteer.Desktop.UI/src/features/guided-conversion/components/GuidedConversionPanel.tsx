import { AlertTriangle } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { useRevitStatus } from '@/features/health-shell/api/useRevitStatus';
import { GuidedTemplateField } from '@/features/guided-conversion/components/GuidedTemplateField';
import { GuidedReview } from '@/features/guided-conversion/components/GuidedReview';
import { usePreflightValidationState } from '@/features/preflight-exceptions/api/usePreflightExceptions';
import { useConversionMode } from '@/features/guided-conversion/store/useConversionMode';
import {
  useCadCoordinationQuery,
  useCurrentConversionRequest,
  useValidateConversionMutation,
} from '@/features/project-import/api/useConversionPipeline';
import { CadIntakeSection } from '@/features/project-import/components/CadIntakeSection';
import { FirmProfileSection } from '@/features/project-import/components/FirmProfileSection';
import { ProfileRulesSheet } from '@/features/project-import/components/ProfileRulesSheet';
import { CadFileCoordinationSheet } from '@/features/project-import/components/CadFileCoordinationSheet';
import { CoordinationDecisionCard } from '@/features/project-import/components/CoordinationDecisionCard';
import { BuildProgressSection } from '@/features/project-import/components/BuildProgressSection';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import { usePreflightStore } from '@/features/preflight-exceptions/store/usePreflightStore';
import { getLocaleDirection, useShellStore } from '@/shared/stores/useShellStore';
import { Alert, AlertDescription, AlertTitle } from '@/shared/ui/alert';
import { Button } from '@/shared/ui/button';
import { Label } from '@/shared/ui/label';
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/shared/ui/select';

export function GuidedConversionPanel() {
  const { i18n } = useTranslation();
  const uiLanguage = useShellStore((s) => s.locale);
  const languageOverride = useConversionMode((s) => s.language);
  const language = languageOverride ?? uiLanguage;
  const setLanguage = useConversionMode((s) => s.setLanguage);
  const t = i18n.getFixedT(language);
  const revit = useRevitStatus();
  const { request } = useCurrentConversionRequest();
  const coordination = useCadCoordinationQuery();
  const validate = useValidateConversionMutation();
  const { hasValidatedCurrentInputs } = usePreflightValidationState();
  const revision = useProjectImportStore((s) => s.validationRevision);
  const status = useProjectImportStore((s) => s.jobStatus);
  const files = useProjectImportStore((s) => s.files);
  const setDrawerOpen = usePreflightStore((s) => s.setDrawerOpen);
  const busy = status === 'running' || status === 'validating' || validate.isPending;
  const blocked = revit.isError || revit.data?.connected === false;
  const canValidate = Boolean(request && files.length && !busy);

  function prepare() {
    if (canValidate && request) validate.mutate(request);
  }

  return (
    <aside className="flex min-h-0 w-full max-w-[384px] shrink-0 flex-col overflow-hidden border-s border-border bg-card max-sm:max-w-[75vw]"
      aria-labelledby="guided-title">
      <div className="min-h-0 flex-1 space-y-4 overflow-y-auto p-4" lang={language} dir={getLocaleDirection(language)}>
        <h2 id="guided-title" className="font-semibold">{t('guided.prepare')}</h2>
        {blocked && (
          <Alert variant="destructive" className="border-status-red-border bg-status-red-bg">
            <AlertTriangle aria-hidden="true" />
            <AlertTitle>{t('guided.disconnected')}</AlertTitle>
            <AlertDescription className="space-y-2">
              <p>{t('guided.reconnectHelp')}</p>
              <Button type="button" variant="outline" disabled={revit.isFetching} onClick={() => void revit.refetch()}>
                {t('guided.retryConnection')}
              </Button>
            </AlertDescription>
          </Alert>
        )}
        <div dir={getLocaleDirection(uiLanguage)} lang={uiLanguage} className="space-y-3">
          <CadIntakeSection />
          <FirmProfileSection />
          <CoordinationDecisionCard isFetching={coordination.isFetching} />
        </div>
        <GuidedTemplateField t={t} disabled={busy} />
        <div className="space-y-2">
          <Label htmlFor="guided-language">{t('guided.language')}</Label>
          <Select value={languageOverride ?? 'app'} dir={getLocaleDirection(language)} onValueChange={(value) => {
            if (value === 'app') setLanguage(null);
            else if (value === 'en' || value === 'ar') setLanguage(value);
          }}>
            <SelectTrigger id="guided-language" className="w-full"><SelectValue /></SelectTrigger>
            <SelectContent>
              <SelectItem value="app">{t('guided.useAppLanguage', { language: uiLanguage === 'en' ? 'English' : 'العربية' })}</SelectItem>
              <SelectItem value="en">English</SelectItem>
              <SelectItem value="ar">العربية</SelectItem>
            </SelectContent>
          </Select>
        </div>
        <div className="flex flex-wrap gap-2">
          <Button type="button" disabled={!canValidate} onClick={prepare}>
            {blocked ? t('guided.localPrep') : t('guided.checkReadiness')}
          </Button>
        </div>
        <BuildProgressSection compact onRetry={() => setDrawerOpen(true)} onRetryValidate={prepare} />
        <GuidedReview t={t} language={language} connected={!revit.isError && revit.data?.connected === true}
          ready={hasValidatedCurrentInputs && !busy} revision={revision} onReview={() => setDrawerOpen(true)} />
      </div>
      <ProfileRulesSheet />
      <CadFileCoordinationSheet />
    </aside>
  );
}
