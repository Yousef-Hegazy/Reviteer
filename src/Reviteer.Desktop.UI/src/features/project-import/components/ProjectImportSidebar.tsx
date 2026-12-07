import { AlertCircle, CheckSquare, Loader2, PanelLeftClose, PanelLeftOpen, Zap } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { useGuidedSession } from '@/features/guided-conversion/api/useGuidedQuestions';
import { AdvancedClarifications } from '@/features/guided-conversion/components/AdvancedClarifications';
import {
  useCadCoordinationQuery,
  useConversionPollQuery,
  useCurrentConversionRequest,
  useImportCacheCleanupEffect,
  useBrowseOutputMutation,
  useValidateConversionMutation,
} from '@/features/project-import/api/useConversionPipeline';
import { useBuildAuthority } from '@/features/project-import/api/useBuildAuthority';
import { BuildProgressSection } from '@/features/project-import/components/BuildProgressSection';
import { CadFileCoordinationSheet } from '@/features/project-import/components/CadFileCoordinationSheet';
import { getImportActionDisabledReason } from '@/features/project-import/components/importActionDisabledReason';
import { CadIntakeSection } from '@/features/project-import/components/CadIntakeSection';
import { CoordinationDecisionCard } from '@/features/project-import/components/CoordinationDecisionCard';
import { FirmProfileSection } from '@/features/project-import/components/FirmProfileSection';
import { NoMappedLayersAlert } from '@/features/project-import/components/NoMappedLayersAlert';
import { ProfileRulesSheet } from '@/features/project-import/components/ProfileRulesSheet';
import { PreflightSummaryCard } from '@/features/preflight-exceptions/components/PreflightSummaryCard';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import { useBuildAuthorityStore } from '@/features/project-import/store/useBuildAuthorityStore';
import {
  usePreflightDiagnosticsQuery,
  usePreflightValidationState,
} from '@/features/preflight-exceptions/api/usePreflightExceptions';
import { usePreflightStore } from '@/features/preflight-exceptions/store/usePreflightStore';
import { useShellStore } from '@/shared/stores/useShellStore';
import type { SidebarTab } from '@/features/project-import/types';
import { LayerControls } from '@/features/viewport-3d/components/LayerControls';
import { Alert, AlertDescription } from '@/shared/ui/alert';
import { Button } from '@/shared/ui/button';
import { Tabs, TabsContent, TabsList, TabsTrigger } from '@/shared/ui/tabs';
import { Tooltip, TooltipContent, TooltipTrigger } from '@/shared/ui/tooltip';

export function ProjectImportSidebar({ backgroundOnly = false }: { backgroundOnly?: boolean } = {}) {
  const { t } = useTranslation();
  const uiLanguage = useShellStore((s) => s.locale);

  const activeTab = useProjectImportStore((s) => s.activeTab);
  const isCollapsed = useProjectImportStore((s) => s.isCollapsed);
  const files = useProjectImportStore((s) => s.files);
  const jobStatus = useProjectImportStore((s) => s.jobStatus);
  const isStartingJob = useProjectImportStore((s) => s.isStartingJob);
  const error = useProjectImportStore((s) => s.error);

  const setActiveTab = useProjectImportStore((s) => s.setActiveTab);
  const toggleCollapsed = useProjectImportStore((s) => s.toggleCollapsed);

  const { request, inputKey, selectedProfile } = useCurrentConversionRequest();
  const coordinationQuery = useCadCoordinationQuery();
  const storedCoordinationDecision = useProjectImportStore((s) => s.coordinationDecision);
  const coordinationDecision = coordinationQuery.data ?? storedCoordinationDecision;
  const validateMutation = useValidateConversionMutation();
  const { review: reviewMutation, start: startMutation } = useBuildAuthority();
  const browseOutputMutation = useBrowseOutputMutation();
  const outputPath = useProjectImportStore((s) => s.outputPath);
  const overwriteApprovedForPath = useProjectImportStore((s) => s.overwriteApprovedPath === s.outputPath);
  const buildReview = useBuildAuthorityStore((s) => s.review);
  const authorityInputKey = useBuildAuthorityStore((s) => s.inputKey);
  const hostPreviewRevision = useProjectImportStore((s) => s.hostPreviewRevision);
  const reviewedFingerprint = useProjectImportStore((s) => s.reviewedFingerprint);
  const hasCurrentBuildReview = Boolean(
    buildReview &&
    authorityInputKey === inputKey &&
    (hostPreviewRevision === null || buildReview.revision === hostPreviewRevision) &&
    (!reviewedFingerprint || buildReview.fingerprint === reviewedFingerprint),
  );
  const { hasValidatedCurrentInputs, needsValidation } = usePreflightValidationState();
  const diagnosticsQuery = usePreflightDiagnosticsQuery();
  const diagnostics = needsValidation ? undefined : diagnosticsQuery.data;
  const buildableCount = diagnostics?.buildSummary
    ? diagnostics.buildSummary.buildableGeometryCount
    : (diagnostics?.readyCount ?? 0);
  useImportCacheCleanupEffect();
  useConversionPollQuery();

  const isBusy = jobStatus === 'running' || jobStatus === 'validating' || isStartingJob;
  const pendingScopeChanges = usePreflightStore((s) => s.pendingScopeChanges);
  const scopeSyncError = usePreflightStore((s) => s.scopeSyncError);
  const isScopeBlocked = pendingScopeChanges > 0 || Boolean(scopeSyncError);
  const isCoordinationBlocked = Boolean(coordinationDecision && !coordinationDecision.canBuild);
  const canExecute = files.length > 0 && Boolean(selectedProfile) && !isBusy;
  const actionDisabledReason = getImportActionDisabledReason({
    hasFiles: files.length > 0,
    hasProfile: Boolean(selectedProfile),
    isBusy,
    isMutationPending: startMutation.isPending || reviewMutation.isPending || validateMutation.isPending,
    isScopeBlocked,
    isCoordinationBlocked,
  });
  const actionDisabledText = actionDisabledReason
    ? t(`projectImport.disabledReason${{
        noDrawing: 'NoDrawing',
        noProfile: 'NoProfile',
        busy: 'Busy',
        scope: 'Scope',
        coordination: 'Coordination',
      }[actionDisabledReason]}`)
    : null;

  const handleConvert = () => {
    if (!request || !inputKey || isBusy || startMutation.isPending || reviewMutation.isPending || isCoordinationBlocked) {
      return;
    }
    const overwriteApproved = useProjectImportStore.getState().overwriteApprovedPath === outputPath;
    if (hasCurrentBuildReview && buildReview?.outputExists && !buildReview.overwriteApproved && !overwriteApproved) {
      browseOutputMutation.mutate(outputPath);
      return;
    }
    if (isScopeBlocked) {
      usePreflightStore.getState().setDrawerOpen(true);
      return;
    }
    if (hasValidatedCurrentInputs) {
      if (diagnosticsQuery.isFetching || diagnosticsQuery.isError) {
        usePreflightStore.getState().setDrawerOpen(true);
        return;
      }
      if (diagnostics && (buildableCount === 0 || diagnostics.redCount > 0 || diagnostics.amberCount > 0)) {
        usePreflightStore.getState().setDrawerOpen(true);
        return;
      }
    } else if (
      diagnostics &&
      buildableCount === 0 &&
      (error === 'NO_MAPPED_ELEMENTS' || diagnostics.items.length > 0)
    ) {
      usePreflightStore.getState().setDrawerOpen(true);
      return;
    }
    if (error?.startsWith('REVALIDATION_REQUIRED:') && !hasValidatedCurrentInputs) {
      validateMutation.mutate(request);
      return;
    }
    if (!hasValidatedCurrentInputs) {
      validateMutation.mutate(request);
      return;
    }
    if (!hasCurrentBuildReview || !buildReview) {
      const state = useBuildAuthorityStore.getState();
      const guidedIntentId = useGuidedSession.getState().intent?.id;
      const intentId = state.inputKey === inputKey && state.intentId && (!guidedIntentId || guidedIntentId === state.intentId)
        ? state.intentId
        : guidedIntentId ?? crypto.randomUUID();
      reviewMutation.mutate({ intentId, inputKey });
      return;
    }
    startMutation.mutate({ intentId: buildReview.intentId, inputKey, overwriteExisting: overwriteApproved }, {
      onError: (buildError) => {
        if (buildError instanceof Error && buildError.message.startsWith('REVALIDATION_REQUIRED:')) {
          validateMutation.mutate(request);
        }
      },
    });
  };

  const handleValidate = () => {
    if (request && !isBusy) {
      validateMutation.mutate(request);
    }
  };

  if (backgroundOnly) return null;

  if (isCollapsed) {
    return (
      <aside
        aria-label={t('projectImport.sidebarLabel')}
        className="flex h-full w-12 shrink-0 flex-col items-center border-e border-border bg-card py-2.5"
      >
        <Tooltip>
          <TooltipTrigger asChild>
            <Button
              type="button"
              variant="ghost"
              size="icon-sm"
              onClick={toggleCollapsed}
              aria-label={t('projectImport.expandSidebar')}
            >
              <PanelLeftOpen className="size-4 rtl:rotate-180" />
            </Button>
          </TooltipTrigger>
          <TooltipContent side="end">{t('projectImport.expandSidebar')}</TooltipContent>
        </Tooltip>
      </aside>
    );
  }

  return (
    <aside
      aria-label={t('projectImport.sidebarLabel')}
      className="flex h-full min-h-0 w-full min-w-0 shrink-0 flex-col overflow-x-hidden border-e border-border bg-card"
    >
      <Tabs
        value={activeTab}
        onValueChange={(value) => setActiveTab(value as SidebarTab)}
        className="flex min-h-0 min-w-0 flex-1 flex-col gap-0"
      >
        <div className="flex min-w-0 shrink-0 items-center gap-2 border-b border-border bg-muted px-2.5 py-2">
          <TabsList className="grid flex-1 grid-cols-3">
            <TabsTrigger value="import" className="text-xs">
              {t('projectImport.tabs.import')}
            </TabsTrigger>
            <TabsTrigger value="layers" className="text-xs">
              {t('projectImport.tabs.layers')}
            </TabsTrigger>
            <TabsTrigger value="audit" className="text-xs" onClick={() => setActiveTab('audit')}>
              {t('projectImport.tabs.audit')}
            </TabsTrigger>
          </TabsList>

          <Tooltip>
            <TooltipTrigger asChild>
              <Button
                type="button"
                variant="ghost"
                size="icon-sm"
                onClick={toggleCollapsed}
                aria-label={t('projectImport.collapseSidebar')}
              >
                <PanelLeftClose className="size-4 rtl:rotate-180" />
              </Button>
            </TooltipTrigger>
            <TooltipContent side="end">{t('projectImport.collapseSidebar')}</TooltipContent>
          </Tooltip>
        </div>

        <TabsContent value="layers" className="min-h-0 min-w-0 flex-1 overflow-x-hidden overflow-y-auto"><LayerControls /></TabsContent>

        <TabsContent value="import" className="flex min-h-0 min-w-0 flex-1 flex-col overflow-hidden">
          <div data-testid="project-import-scroll-body" className="min-h-0 min-w-0 flex-1 overflow-x-hidden overflow-y-auto">
            <div className="min-w-0 space-y-3 p-3">
              <CadIntakeSection />
              <FirmProfileSection />
              <AdvancedClarifications />
              <CoordinationDecisionCard isFetching={coordinationQuery.isFetching} />

              {hasValidatedCurrentInputs && diagnosticsQuery.isFetching && !diagnostics && (
                <Alert className="min-w-0 border-border bg-muted px-2.5 py-2">
                  <Loader2 className="size-3.5 shrink-0 animate-spin" aria-hidden="true" />
                  <AlertDescription className="min-w-0 text-xs text-muted-foreground">
                    <span>{t('preflight.loadingDiagnostics')}</span>
                  </AlertDescription>
                </Alert>
              )}
              {hasValidatedCurrentInputs && diagnosticsQuery.isError && (
                <Alert variant="destructive" className="min-w-0 border-status-red-border bg-status-red-bg px-2.5 py-2">
                  <AlertCircle className="size-3.5 shrink-0" aria-hidden="true" />
                  <AlertDescription className="min-w-0 gap-2 text-xs">
                    <p className="w-full min-w-0 whitespace-normal break-words leading-snug">
                      {t('preflight.diagnosticsLoadFailed')}
                    </p>
                    <div className="flex flex-wrap items-center gap-1.5">
                      <Button
                        type="button"
                        variant="outline"
                        size="xs"
                        disabled={diagnosticsQuery.isFetching}
                        onClick={() => void diagnosticsQuery.refetch()}
                      >
                        {t('preflight.retry')}
                      </Button>
                      <Button
                        type="button"
                        variant="ghost"
                        size="xs"
                        onClick={() => usePreflightStore.getState().setDrawerOpen(true)}
                      >
                        {t('preflight.openLayerMapper')}
                      </Button>
                    </div>
                  </AlertDescription>
                </Alert>
              )}
              {hasValidatedCurrentInputs &&
                diagnostics &&
                !diagnosticsQuery.isFetching &&
                !diagnosticsQuery.isError &&
                buildableCount === 0 &&
                error !== 'NO_MAPPED_ELEMENTS' && <NoMappedLayersAlert />}
              <BuildProgressSection onRetry={handleConvert} onRetryValidate={handleValidate} />
            </div>
          </div>
        </TabsContent>

        <TabsContent value="audit" className="min-h-0 min-w-0 flex-1 overflow-x-hidden overflow-y-auto">
          <div className="min-w-0 space-y-2 p-3">
            {diagnostics ? (
              <PreflightSummaryCard
                buildSummary={diagnostics.buildSummary}
                excludedSummary={diagnostics.excludedSummary}
                unknownLayers={diagnostics.unknownLayers}
                regions={diagnostics.regions}
                selectedRegionId={diagnostics.selectedRegionId}
                amberCount={diagnostics.amberCount}
                canBuildModel={diagnostics.redCount === 0 && buildableCount > 0}
              />
            ) : (
              <Alert className="min-w-0 border-border bg-muted px-2.5 py-2">
                <AlertDescription className="min-w-0 text-xs text-muted-foreground">
                  {t('preflight.validationRequired')}
                </AlertDescription>
              </Alert>
            )}
            <Button
              type="button"
              variant="outline"
              size="sm"
              className="w-full"
              onClick={() => usePreflightStore.getState().setDrawerOpen(true)}
            >
              {t('preflight.openLayerMapper')}
            </Button>
          </div>
        </TabsContent>

        <div data-testid="project-import-action-dock" className="flex shrink-0 flex-wrap items-center gap-2 border-t border-border bg-card p-3">
          <Button
            type="button"
            className="min-w-0 flex-1 text-xs"
            disabled={!canExecute || startMutation.isPending || reviewMutation.isPending || isScopeBlocked || isCoordinationBlocked}
            onClick={handleConvert}
          >
            <Zap className="size-3.5" aria-hidden="true" />
            <span>{hasCurrentBuildReview && buildReview?.outputExists && !buildReview.overwriteApproved && !overwriteApprovedForPath
              ? t('projectImport.changeOutput')
              : hasCurrentBuildReview
                ? t('guided.acceptAndBuild', {
                    defaultValue: uiLanguage.startsWith('ar') ? 'اعتماد وبناء في Revit' : 'Accept & Build in Revit',
                  })
                : t('projectImport.convertAndBuild')}</span>
          </Button>

          <Button
            type="button"
            variant="outline"
            className="shrink-0 text-xs"
            disabled={!canExecute || validateMutation.isPending}
            onClick={handleValidate}
          >
            <CheckSquare className="size-3.5" aria-hidden="true" />
            <span>{t('projectImport.validate')}</span>
          </Button>
          {actionDisabledText && (
            <p data-testid="project-import-action-reason" className="w-full text-xs text-muted-foreground text-start">
              {actionDisabledText}
            </p>
          )}
        </div>
      </Tabs>

      <ProfileRulesSheet />
      <CadFileCoordinationSheet />
    </aside>
  );
}
