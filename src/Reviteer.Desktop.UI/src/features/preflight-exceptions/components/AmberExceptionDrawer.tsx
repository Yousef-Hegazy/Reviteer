import { useEffect, useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import {
  useAcceptSuggestedMappingsMutation,
  useExcludeElementsMutation,
  usePreflightDiagnosticsQuery,
  usePreflightValidationState,
  useIgnoreLayersMutation,
  useResetOverridesMutation,
  useRestoreElementsMutation,
} from '@/features/preflight-exceptions/api/usePreflightExceptions';
import { deriveUnknownLayers } from '@/features/preflight-exceptions/api/preflightFixtures';
import { DrawerExceptionsBody } from '@/features/preflight-exceptions/components/DrawerExceptionsBody';
import {
  DrawerEditorPane,
  DrawerFooterSection,
} from '@/features/preflight-exceptions/components/DrawerFooterSection';
import {
  DrawerHeaderSection,
  DrawerToolbarSection,
} from '@/features/preflight-exceptions/components/DrawerHeaderSection';
import { useAcceptAndBuild } from '@/features/preflight-exceptions/components/useAcceptAndBuild';
import {
  useDrawerDerivedItems,
  useViewportHighlightSync,
} from '@/features/preflight-exceptions/components/useDrawerDerivedItems';
import { usePreflightStore } from '@/features/preflight-exceptions/store/usePreflightStore';
import {
  useBrowseOutputMutation,
  useValidateConversionMutation,
} from '@/features/project-import/api/useConversionPipeline';
import { useBuildAuthority } from '@/features/project-import/api/useBuildAuthority';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import { useBuildAuthorityStore } from '@/features/project-import/store/useBuildAuthorityStore';
import { useViewportStore } from '@/features/viewport-3d/store/useViewportStore';
import { useShellStore } from '@/shared/stores/useShellStore';
import { cn } from '@/shared/ui/cn';
import { Sheet, SheetContent } from '@/shared/ui/sheet';

export function AmberExceptionDrawer() {
  const { t } = useTranslation();
  const [expanded, setExpanded] = useState<string | null>(null);
  const [page, setPage] = useState(0);
  const [blockedReason, setBlockedReason] = useState<string | null>(null);
  const locale = useShellStore((s) => s.locale);
  const drawerOpen = usePreflightStore((s) => s.drawerOpen);
  const setDrawerOpen = usePreflightStore((s) => s.setDrawerOpen);
  const editorOpen = usePreflightStore((s) => s.editorOpen);
  const setEditorOpen = usePreflightStore((s) => s.setEditorOpen);
  const expandedReview = usePreflightStore((s) => s.expandedReview);
  const activeTier = usePreflightStore((s) => s.activeTier);
  const setActiveTier = usePreflightStore((s) => s.setActiveTier);
  const reasonFilter = usePreflightStore((s) => s.reasonFilter);
  const searchQuery = usePreflightStore((s) => s.searchQuery);
  const pendingScopeChanges = usePreflightStore((s) => s.pendingScopeChanges);
  const scopeSyncError = usePreflightStore((s) => s.scopeSyncError);

  const jobStatus = useProjectImportStore((s) => s.jobStatus);
  const isStartingJob = useProjectImportStore((s) => s.isStartingJob);
  const importError = useProjectImportStore((s) => s.error);

  const selectedId = useViewportStore((s) => s.selected);
  const focusedRegionId = useViewportStore((s) => s.focusedRegionId);
  const selectViewportElement = useViewportStore((s) => s.select);

  const { request, inputKey, importRevision, validationRevision, hasFiles, needsValidation } = usePreflightValidationState();
  const diagnosticsQuery = usePreflightDiagnosticsQuery();
  const validateMutation = useValidateConversionMutation();
  const { review: reviewMutation, start: startMutation } = useBuildAuthority();
  const browseOutputMutation = useBrowseOutputMutation();
  const buildReview = useBuildAuthorityStore((s) => s.review);
  const authorityInputKey = useBuildAuthorityStore((s) => s.inputKey);
  const hostPreviewRevision = useProjectImportStore((s) => s.hostPreviewRevision);
  const reviewedFingerprint = useProjectImportStore((s) => s.reviewedFingerprint);
  const outputPath = useProjectImportStore((s) => s.outputPath);
  const overwriteApprovedForPath = useProjectImportStore((s) => s.overwriteApprovedPath === s.outputPath);
  const hasCurrentBuildReview = Boolean(
    buildReview &&
    inputKey &&
    authorityInputKey === inputKey &&
    (hostPreviewRevision === null || buildReview.revision === hostPreviewRevision) &&
    (!reviewedFingerprint || buildReview.fingerprint === reviewedFingerprint),
  );
  const resetMutation = useResetOverridesMutation();
  const ignoreMutation = useIgnoreLayersMutation();
  const excludeElementsMutation = useExcludeElementsMutation();
  const restoreElementsMutation = useRestoreElementsMutation();
  const acceptSuggestionsMutation = useAcceptSuggestedMappingsMutation();

  useEffect(() => {
    setExpanded(null);
    setPage(0);
    setBlockedReason(null);
  }, [importRevision]);

  useEffect(() => {
    if (activeTier !== 'tier1') {
      setEditorOpen(true);
    }
  }, [activeTier, setEditorOpen]);

  const isLoadingDiagnostics =
    jobStatus === 'validating' || (diagnosticsQuery.isFetching && !diagnosticsQuery.data);
  const isRefreshingDiagnostics = diagnosticsQuery.isFetching && Boolean(diagnosticsQuery.data);
  const isDiagnosticsError = diagnosticsQuery.isError;
  const data = needsValidation || isDiagnosticsError ? undefined : diagnosticsQuery.data;

  useViewportHighlightSync(data, hasFiles, validationRevision);

  const items = useMemo(() => data?.items ?? [], [data?.items]);
  const {
    suggestedBuildingItems,
    nonBuildingIgnoreSummary,
    countsByFilter,
    groups,
    selectedItem,
    layerMatchCount,
  } = useDrawerDerivedItems(items, searchQuery, reasonFilter, selectedId);

  const closeDrawer = () => {
    setDrawerOpen(false);
    setExpanded(null);
    setBlockedReason(null);
    useViewportStore.getState().focusLayer(null);
  };

  const buildableCount = data?.buildSummary ? data.buildSummary.buildableGeometryCount : (data?.readyCount ?? 0);
  const regions = data?.regions ?? [];
  const includedCount =
    regions.length > 1
      ? regions.reduce((sum, region) => sum + (region.activeCount ?? region.elementCount), 0)
      : buildableCount;
  const totalScopeCount =
    regions.length > 1
      ? regions.reduce((sum, region) => sum + region.elementCount, 0)
      : null;
  const unknownLayers = useMemo(
    () => data?.unknownLayers ?? deriveUnknownLayers(items),
    [data?.unknownLayers, items],
  );
  const hasPendingScopeChange =
    pendingScopeChanges > 0 ||
    excludeElementsMutation.isPending ||
    restoreElementsMutation.isPending ||
    ignoreMutation.isPending ||
    resetMutation.isPending;
  const isScopeBlocked = hasPendingScopeChange || Boolean(scopeSyncError);
  const canBuildModel = Boolean(
    data &&
      buildableCount > 0 &&
      data.redCount === 0 &&
      !isDiagnosticsError &&
      !needsValidation &&
      !isScopeBlocked,
  );
  const isBuildSubmitting =
    isStartingJob || startMutation.isPending || reviewMutation.isPending || jobStatus === 'running' || jobStatus === 'validating';
  const activeBlockedReason =
    scopeSyncError ??
    (hasPendingScopeChange
      ? t('preflight.scopeSyncPending')
      : blockedReason ?? (canBuildModel ? null : importError === 'NO_MAPPED_ELEMENTS' ? t('revit.noMapped') : null));
  const isGenuinelyClean = Boolean(
    data &&
      buildableCount > 0 &&
      data.amberCount === 0 &&
      data.redCount === 0 &&
      groups.length === 0 &&
      !searchQuery.trim() &&
      reasonFilter === 'all',
  );

  const handleAcceptAndBuild = useAcceptAndBuild({
    request,
    inputKey,
    validationRevision,
    needsValidation,
    isDiagnosticsError,
    data,
    buildableCount,
    hasPendingScopeChange,
    scopeSyncError,
    isBuildSubmitting,
    hasCurrentBuildReview,
    outputPath,
    setBlockedReason,
    closeDrawer,
    validateMutation,
    reviewMutation,
    startMutation,
    browseOutputMutation,
  });

  const needsOutputChange =
    hasCurrentBuildReview && buildReview?.outputExists && !buildReview.overwriteApproved && !overwriteApprovedForPath;

  return (
    <Sheet open={drawerOpen} onOpenChange={(open) => { if (!open) closeDrawer(); else setDrawerOpen(true); }}>
      <SheetContent
        side={locale === 'ar' ? 'left' : 'right'}
        className={cn(
          'flex h-full max-h-dvh w-full flex-col gap-0 overflow-hidden p-0 text-start',
          expandedReview ? 'sm:max-w-3xl' : 'sm:max-w-md',
        )}
      >
        <DrawerHeaderSection
          isLoadingDiagnostics={isLoadingDiagnostics}
          isDiagnosticsError={isDiagnosticsError}
          needsValidation={needsValidation}
          readyCount={data?.readyCount ?? 0}
          amberCount={data?.amberCount ?? 0}
          redCount={data?.redCount ?? 0}
        />

        <DrawerToolbarSection
          isBuildSubmitting={isBuildSubmitting}
          isAcceptPending={acceptSuggestionsMutation.isPending}
          isIgnorePending={ignoreMutation.isPending}
          suggestedBuildingItems={suggestedBuildingItems}
          nonBuildingIgnoreSummary={nonBuildingIgnoreSummary}
          countsByFilter={countsByFilter}
          onAcceptSuggested={() => acceptSuggestionsMutation.mutate(suggestedBuildingItems)}
          onIgnoreNonBuilding={() => ignoreMutation.mutate(nonBuildingIgnoreSummary.layers)}
        />

        <DrawerExceptionsBody
          isLoadingDiagnostics={isLoadingDiagnostics}
          isRefreshingDiagnostics={isRefreshingDiagnostics}
          isDiagnosticsError={isDiagnosticsError}
          diagnosticsError={diagnosticsQuery.error}
          isDiagnosticsFetching={diagnosticsQuery.isFetching}
          needsValidation={needsValidation}
          canValidate={Boolean(request)}
          isValidatePending={validateMutation.isPending}
          isIgnorePending={ignoreMutation.isPending || excludeElementsMutation.isPending || restoreElementsMutation.isPending}
          isGenuinelyClean={isGenuinelyClean}
          canBuildModel={canBuildModel}
          amberCount={data?.amberCount ?? 0}
          buildSummary={data?.buildSummary}
          excludedSummary={data?.excludedSummary}
          unknownLayers={unknownLayers}
          selectedRegionId={data?.selectedRegionId}
          focusedRegionId={focusedRegionId}
          groups={groups}
          textItems={data?.textItems ?? []}
          searchQuery={searchQuery}
          regions={regions}
          expanded={expanded}
          page={page}
          onRetryDiagnostics={() => void diagnosticsQuery.refetch()}
          onValidate={() => {
            if (request) validateMutation.mutate(request);
          }}
          onToggleLayer={(layer, isExpanded) => {
            setPage(0);
            setExpanded(isExpanded ? null : layer);
            useViewportStore.getState().focusLayer(isExpanded ? null : layer);
          }}
          onMapLayer={(elementId, layer) => {
            selectViewportElement(elementId);
            setActiveTier('tier1');
            setEditorOpen(true);
            useViewportStore.getState().focusLayer(layer);
          }}
          onIgnoreLayer={(layer) => ignoreMutation.mutate([layer])}
          onFocusRegion={(region) => {
            useViewportStore.getState().focusRegion(focusedRegionId === region.id ? null : region);
          }}
          onKeepOnlyRegion={(region) => {
            const keep = new Set(region.elementIds);
            const otherRegionIds = regions
              .filter((r) => r.id !== region.id)
              .flatMap((r) => r.elementIds);
            const otherItemIds = items
              .filter((item) => !keep.has(item.elementId))
              .map((item) => item.elementId);
            excludeElementsMutation.mutate(Array.from(new Set([...otherRegionIds, ...otherItemIds])));
          }}
          onExcludeRegion={(region) => {
            excludeElementsMutation.mutate(region.elementIds);
          }}
          onRestoreRegion={(region) => restoreElementsMutation.mutate(region.elementIds)}
          onEditRegionRole={(region) => {
            const importStore = useProjectImportStore.getState();
            const targetFile =
              (region.filePath
                ? importStore.files.find(
                    (f) => f.path.toLowerCase() === region.filePath!.toLowerCase(),
                  )
                : null) ?? importStore.files[0];
            if (!targetFile) return;
            closeDrawer();
            importStore.setEditingCoordinationFileId(targetFile.id);
          }}
          onSelectElement={(elementId) => {
            selectViewportElement(elementId);
            setEditorOpen(true);
          }}
          onPageChange={setPage}
        />

        {editorOpen && <DrawerEditorPane selectedItem={selectedItem} layerMatchCount={layerMatchCount} />}

        <DrawerFooterSection
          activeBlockedReason={activeBlockedReason}
          isBuildSubmitting={isBuildSubmitting}
          isResetPending={resetMutation.isPending}
          isLoadingDiagnostics={isLoadingDiagnostics}
          isRefreshingDiagnostics={isRefreshingDiagnostics}
          isDiagnosticsError={isDiagnosticsError}
          needsValidation={needsValidation}
          isScopeBlocked={isScopeBlocked}
          isAcceptPending={acceptSuggestionsMutation.isPending}
          includedLabel={
            totalScopeCount !== null
              ? t('preflight.includedOfTotal', { included: includedCount, total: totalScopeCount })
              : t('preflight.includedCount', { count: includedCount })
          }
          buildLabel={needsOutputChange ? t('projectImport.changeOutput') : t('preflight.acceptAndBuild')}
          onReset={() => resetMutation.mutate()}
          onAcceptAndBuild={() => void handleAcceptAndBuild()}
        />
      </SheetContent>
    </Sheet>
  );
}
