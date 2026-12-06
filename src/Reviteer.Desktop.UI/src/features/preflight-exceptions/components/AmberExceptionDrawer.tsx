import { useEffect, useMemo, useState } from 'react';
import { AlertCircle, ChevronDown, Loader2, Maximize2, Minimize2, Search, SlidersHorizontal } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { useGuidedSession } from '@/features/guided-conversion/api/useGuidedQuestions';
import { useConversionMode } from '@/features/guided-conversion/store/useConversionMode';
import { useRevitStatus } from '@/features/health-shell/api/useRevitStatus';
import {
  BUILDING_SUGGESTION_CATEGORIES,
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
import { Tier1RemapPanel } from '@/features/preflight-exceptions/components/Tier1RemapPanel';
import { Tier2TolerancePanel } from '@/features/preflight-exceptions/components/Tier2TolerancePanel';
import { Tier3WallTypePanel } from '@/features/preflight-exceptions/components/Tier3WallTypePanel';
import { usePreflightStore } from '@/features/preflight-exceptions/store/usePreflightStore';
import type {
  ExceptionFilter,
  PreflightExceptionItem,
  TierTab,
} from '@/features/preflight-exceptions/types';
import {
  useBrowseOutputMutation,
  useValidateConversionMutation,
} from '@/features/project-import/api/useConversionPipeline';
import { useBuildAuthority } from '@/features/project-import/api/useBuildAuthority';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import { useBuildAuthorityStore } from '@/features/project-import/store/useBuildAuthorityStore';
import { useViewportStore } from '@/features/viewport-3d/store/useViewportStore';
import { useShellStore } from '@/shared/stores/useShellStore';
import { Alert, AlertDescription } from '@/shared/ui/alert';
import { Badge } from '@/shared/ui/badge';
import { Button } from '@/shared/ui/button';
import { cn } from '@/shared/ui/cn';
import { Input } from '@/shared/ui/input';
import {
  Sheet,
  SheetContent,
  SheetDescription,
  SheetFooter,
  SheetHeader,
  SheetTitle,
} from '@/shared/ui/sheet';
import { Tabs, TabsContent, TabsList, TabsTrigger } from '@/shared/ui/tabs';

const FILTER_OPTIONS: { key: ExceptionFilter; labelKey: string }[] = [
  { key: 'all', labelKey: 'preflight.filters.all' },
  { key: 'UNMAPPED_LAYER', labelKey: 'preflight.filters.unmapped' },
  { key: 'FALLBACK_FAMILY', labelKey: 'preflight.filters.fallback' },
  { key: 'AMBIGUOUS_MAPPING', labelKey: 'preflight.filters.ambiguous' },
  { key: 'DEVIATION', labelKey: 'preflight.filters.deviation' },
];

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
  const setExpandedReview = usePreflightStore((s) => s.setExpandedReview);
  const activeTier = usePreflightStore((s) => s.activeTier);
  const setActiveTier = usePreflightStore((s) => s.setActiveTier);
  const reasonFilter = usePreflightStore((s) => s.reasonFilter);
  const setReasonFilter = usePreflightStore((s) => s.setReasonFilter);
  const searchQuery = usePreflightStore((s) => s.searchQuery);
  const setSearchQuery = usePreflightStore((s) => s.setSearchQuery);
  const pendingScopeChanges = usePreflightStore((s) => s.pendingScopeChanges);
  const scopeSyncError = usePreflightStore((s) => s.scopeSyncError);

  const jobStatus = useProjectImportStore((s) => s.jobStatus);
  const isStartingJob = useProjectImportStore((s) => s.isStartingJob);
  const importError = useProjectImportStore((s) => s.error);

  const selectedId = useViewportStore((s) => s.selected);
  const focusedRegionId = useViewportStore((s) => s.focusedRegionId);
  const selectViewportElement = useViewportStore((s) => s.select);

  const { request, inputKey, importRevision, validationRevision, hasFiles, needsValidation } = usePreflightValidationState();
  const mode = useConversionMode((s) => s.mode);
  const intent = useGuidedSession((s) => s.intent);
  const reviewApprovalEvidence = useGuidedSession((s) => s.reviewApprovalEvidence);
  const revit = useRevitStatus();
  const guidedApproved = mode === 'advanced' || Boolean(intent && reviewApprovalEvidence &&
    reviewApprovalEvidence.intentId === intent.id &&
    reviewApprovalEvidence.previewRevision === validationRevision &&
    intent.revision === validationRevision);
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

  useEffect(() => {
    const viewport = useViewportStore.getState();
    if (!hasFiles && validationRevision > 0) {
      viewport.replaceHighlights({});
      viewport.setAmbiguousLayers([]);
      return;
    }
    if (!data) return;
    const nextHighlights: Record<string, 'green' | 'amber' | 'red'> = {};
    const nextAmbiguous = new Set<string>();
    for (const item of data.items) {
      const prev = nextHighlights[item.elementId];
      if (item.severity === 'red' || (item.severity === 'amber' && prev !== 'red') || !prev) {
        nextHighlights[item.elementId] = item.severity;
      }
      if (
        item.severity !== 'green' &&
        item.suggestedCategory !== 'Ignore' &&
        (!BUILDING_SUGGESTION_CATEGORIES.has(item.suggestedCategory) ||
          item.reasonCode === 'AMBIGUOUS_MAPPING')
      ) {
        nextAmbiguous.add(item.cadLayer);
      }
    }
    viewport.replaceHighlights(nextHighlights);
    viewport.setAmbiguousLayers(Array.from(nextAmbiguous));
  }, [data, hasFiles, validationRevision]);

  const items = useMemo(() => data?.items ?? [], [data?.items]);

  const suggestedBuildingItems = useMemo(() => {
    const seen = new Set<string>();
    const result: PreflightExceptionItem[] = [];
    for (const item of items) {
      if (item.severity === 'green') continue;
      if (!BUILDING_SUGGESTION_CATEGORIES.has(item.suggestedCategory)) continue;
      const key = item.cadLayer.toLowerCase();
      if (seen.has(key)) continue;
      seen.add(key);
      result.push(item);
    }
    return result;
  }, [items]);

  const nonBuildingIgnoreSummary = useMemo(() => {
    const layers = new Map<string, string>();
    const elementIds = new Set<string>();
    for (const item of items) {
      if (item.severity !== 'green' && item.suggestedCategory === 'Ignore') {
        const key = item.cadLayer.toLowerCase();
        if (!layers.has(key)) layers.set(key, item.cadLayer);
        elementIds.add(item.elementId);
      }
    }
    return {
      layers: Array.from(layers.values()),
      layerCount: layers.size,
      elementCount: elementIds.size,
    };
  }, [items]);

  const countsByFilter = useMemo(() => {
    const counts: Record<ExceptionFilter, number> = {
      all: items.length,
      UNMAPPED_LAYER: 0,
      FALLBACK_FAMILY: 0,
      AMBIGUOUS_MAPPING: 0,
      DEVIATION: 0,
    };
    for (const item of items) {
      if (item.reasonCode !== 'READY') {
        counts[item.reasonCode] += 1;
      }
    }
    return counts;
  }, [items]);

  const filteredItems = useMemo(() => {
    const query = searchQuery.trim().toLowerCase();
    return items.filter((item) => {
      if (reasonFilter !== 'all' && item.reasonCode !== reasonFilter) {
        return false;
      }
      if (!query) return true;
      return (
        item.elementId.toLowerCase().includes(query) ||
        item.cadLayer.toLowerCase().includes(query) ||
        item.suggestedFamily.toLowerCase().includes(query)
      );
    });
  }, [items, reasonFilter, searchQuery]);

  const groups = useMemo(() => {
    const grouped = new Map<string, typeof filteredItems>();
    for (const item of filteredItems) {
      if (item.severity === 'green') continue;
      const key = item.cadLayer.toLowerCase();
      const group = grouped.get(key) ?? [];
      group.push(item);
      grouped.set(key, group);
    }
    return Array.from(grouped.values());
  }, [filteredItems]);

  const selectedItem = useMemo(
    () =>
      items.find((item) => item.elementId === selectedId) ??
      filteredItems[0] ??
      items[0] ??
      null,
    [items, filteredItems, selectedId],
  );

  const layerMatchCount = useMemo(() => {
    if (!selectedItem) return 0;
    return items.filter(
      (item) =>
        item.cadLayer.toLowerCase() === selectedItem.cadLayer.toLowerCase() &&
        item.severity !== 'green',
    ).length;
  }, [items, selectedItem]);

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

  const handleAcceptAndBuild = async () => {
    if (isBuildSubmitting) {
      return;
    }
    if (hasPendingScopeChange) {
      setBlockedReason(t('preflight.scopeSyncPending'));
      return;
    }
    if (scopeSyncError) {
      setBlockedReason(scopeSyncError);
      return;
    }
    if (!request) {
      setBlockedReason(t('preflight.noFilesToBuild'));
      return;
    }
    if (!inputKey) {
      setBlockedReason(t('preflight.noFilesToBuild'));
      return;
    }
    if (needsValidation) {
      setBlockedReason(t('preflight.validationRequired'));
      return;
    }
    if (isDiagnosticsError || !data) {
      setBlockedReason(t('preflight.diagnosticsLoadFailed'));
      return;
    }
    if (data.redCount > 0) {
      setBlockedReason(t('preflight.blockingErrorsRemain'));
      return;
    }
    if (buildableCount === 0) {
      setBlockedReason(t('preflight.noBuildableElements'));
      return;
    }
    if (mode === 'simplified') {
      if (!guidedApproved) {
        setBlockedReason(t('guided.reviewRequired'));
        return;
      }
      const checked = await revit.refetch();
      if (checked.isError || checked.data?.connected !== true) {
        setBlockedReason(t('guided.disconnected'));
        return;
      }
      if (
        useProjectImportStore.getState().validationRevision !== validationRevision ||
        useGuidedSession.getState().intent?.revision !== validationRevision
      ) {
        setBlockedReason(t('preflight.validationRequired'));
        return;
      }
    }
    setBlockedReason(null);
    const overwriteApproved = useProjectImportStore.getState().overwriteApprovedPath === outputPath;
    if (hasCurrentBuildReview && buildReview?.outputExists && !buildReview.overwriteApproved && !overwriteApproved) {
      browseOutputMutation.mutate(outputPath);
      return;
    }
    const state = useBuildAuthorityStore.getState();
    const guidedIntentId = useGuidedSession.getState().intent?.id;
    const intentId = hasCurrentBuildReview && buildReview
      ? buildReview.intentId
      : state.inputKey === inputKey && state.intentId && (!guidedIntentId || guidedIntentId === state.intentId)
        ? state.intentId
        : guidedIntentId ?? crypto.randomUUID();
    startMutation.mutate({ intentId, inputKey, overwriteExisting: overwriteApproved }, {
      onSuccess: closeDrawer,
      onError: (buildError) => {
        if (buildError instanceof Error && buildError.message.startsWith('REVALIDATION_REQUIRED:')) {
          validateMutation.mutate(request, {
            onSuccess: (outcome) => {
              if (outcome.valid && useProjectImportStore.getState().validatedInputKey === inputKey) {
                reviewMutation.mutate({ intentId, inputKey });
              }
            },
          });
        }
      },
    });
  };

  return (
    <Sheet open={drawerOpen} onOpenChange={(open) => { if (!open) closeDrawer(); else setDrawerOpen(true); }}>
      <SheetContent
        side={locale === 'ar' ? 'left' : 'right'}
        className={cn(
          'flex h-full max-h-dvh w-full flex-col gap-0 overflow-hidden p-0 text-start',
          expandedReview ? 'sm:max-w-3xl' : 'sm:max-w-md',
        )}
      >
        <SheetHeader className="shrink-0 border-b bg-muted p-3 pe-10 text-start">
          <div className="flex items-start justify-between gap-2">
            <div className="min-w-0">
              <SheetTitle className="text-base">{t('preflight.drawerTitle')}</SheetTitle>
              <SheetDescription className="text-xs">{t('preflight.drawerSubtitle')}</SheetDescription>
            </div>
            <div className="flex shrink-0 items-center gap-1">
              <Button
                type="button"
                size="xs"
                variant={editorOpen ? 'secondary' : 'outline'}
                data-testid="toggle-mapping-editor"
                aria-expanded={editorOpen}
                onClick={() => setEditorOpen(!editorOpen)}
                className="gap-1 text-[11px]"
              >
                <SlidersHorizontal className="size-3" aria-hidden="true" />
                <span>{editorOpen ? t('preflight.hideEditor') : t('preflight.showEditor')}</span>
              </Button>
              <Button
                type="button"
                size="xs"
                variant={expandedReview ? 'secondary' : 'ghost'}
                data-testid="toggle-expanded-review"
                aria-pressed={expandedReview}
                aria-label={expandedReview ? t('preflight.collapseReview') : t('preflight.expandReview')}
                title={expandedReview ? t('preflight.collapseReview') : t('preflight.expandReview')}
                onClick={() => setExpandedReview(!expandedReview)}
              >
                {expandedReview ? (
                  <Minimize2 className="size-3.5" aria-hidden="true" />
                ) : (
                  <Maximize2 className="size-3.5" aria-hidden="true" />
                )}
              </Button>
            </div>
          </div>
          <div className="flex flex-wrap items-center gap-2 pt-1">
            {isLoadingDiagnostics && (
              <Badge variant="outline" className="gap-1.5 bg-card text-muted-foreground">
                <Loader2 className="size-3 animate-spin" aria-hidden="true" />
                <span>{t('preflight.loadingDiagnostics')}</span>
              </Badge>
            )}
            {!isLoadingDiagnostics && isDiagnosticsError && (
              <Badge variant="outline" className="border-status-red-border bg-status-red-bg text-status-red">
                {t('preflight.diagnosticsErrorShort')}
              </Badge>
            )}
            {!isLoadingDiagnostics && !isDiagnosticsError && needsValidation && (
              <Badge variant="outline" className="bg-card text-muted-foreground">
                {t('preflight.validatePromptShort')}
              </Badge>
            )}
            {!isLoadingDiagnostics && !isDiagnosticsError && !needsValidation && (
              <>
                <Badge variant="outline" className="border-status-green-border bg-status-green-bg text-status-green tabular-nums">
                  {t('preflight.readyCount', { count: data?.readyCount ?? 0 })}
                </Badge>
                <Badge variant="outline" className="border-status-amber-border bg-status-amber-bg text-status-amber tabular-nums">
                  {t('preflight.amberCount', { count: data?.amberCount ?? 0 })}
                </Badge>
                <Badge
                  variant="outline"
                  className={cn(
                    'tabular-nums',
                    (data?.redCount ?? 0) > 0 ? 'border-status-red-border bg-status-red-bg text-status-red' : 'bg-secondary text-secondary-foreground',
                  )}
                >
                  {t('preflight.blockingCount', { count: data?.redCount ?? 0 })}
                </Badge>
              </>
            )}
          </div>
        </SheetHeader>

        <div className="flex shrink-0 flex-col gap-2 border-b bg-card px-4 py-2.5">
          <div className="flex flex-wrap items-center gap-2">
            <Button
              type="button"
              variant="default"
              size="xs"
              className="h-auto whitespace-normal py-1 text-start"
              disabled={isBuildSubmitting || acceptSuggestionsMutation.isPending || suggestedBuildingItems.length === 0}
              onClick={() => acceptSuggestionsMutation.mutate(suggestedBuildingItems)}
            >
              {t('preflight.acceptSuggestedMappings')}
            </Button>
            <Button
              type="button"
              variant="outline"
              size="xs"
              className="h-auto whitespace-normal py-1 text-start"
              disabled={
                isBuildSubmitting ||
                ignoreMutation.isPending ||
                nonBuildingIgnoreSummary.layerCount === 0
              }
              onClick={() => ignoreMutation.mutate(nonBuildingIgnoreSummary.layers)}
            >
              {t('preflight.ignoreNonBuilding', {
                layerCount: nonBuildingIgnoreSummary.layerCount,
                elementCount: nonBuildingIgnoreSummary.elementCount,
              })}
            </Button>
          </div>
          <div className="relative">
            <Search
              className="pointer-events-none absolute top-1/2 start-2.5 size-3.5 -translate-y-1/2 text-muted-foreground"
              aria-hidden="true"
            />
            <Input
              value={searchQuery}
              onChange={(e) => setSearchQuery(e.target.value)}
              placeholder={t('preflight.searchPlaceholder')}
              aria-label={t('preflight.searchPlaceholder')}
              className="h-8 ps-8 text-xs"
            />
          </div>

          <div
            role="group"
            aria-label={t('preflight.filterGroupLabel')}
            className="flex flex-wrap items-center gap-1"
          >
            {FILTER_OPTIONS.map((option) => {
              const active = reasonFilter === option.key;
              return (
                <Button
                  key={option.key}
                  type="button"
                  size="xs"
                  variant={active ? 'default' : 'secondary'}
                  aria-pressed={active}
                  onClick={() => setReasonFilter(option.key)}
                  className="text-xs tabular-nums"
                >
                  {t(option.labelKey, { count: countsByFilter[option.key] })}
                </Button>
              );
            })}
          </div>
        </div>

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

        {editorOpen && (
          <div
            data-testid="mapping-editor-pane"
            className="max-h-[38%] shrink-0 overflow-y-auto border-t bg-muted px-4 py-2.5"
          >
            <div className="mb-2 flex items-center justify-end">
              <Button
                type="button"
                size="xs"
                variant="ghost"
                onClick={() => setEditorOpen(false)}
                className="h-6 gap-1 text-[11px]"
              >
                <ChevronDown className="size-3" aria-hidden="true" />
                <span>{t('preflight.hideEditor')}</span>
              </Button>
            </div>
            <Tabs value={activeTier} onValueChange={(v) => setActiveTier(v as TierTab)}>
              <TabsList className="grid w-full grid-cols-3">
                <TabsTrigger value="tier1" className="text-xs">
                  {t('preflight.tiers.tier1')}
                </TabsTrigger>
                <TabsTrigger value="tier2" className="text-xs">
                  {t('preflight.tiers.tier2')}
                </TabsTrigger>
                <TabsTrigger value="tier3" className="text-xs">
                  {t('preflight.tiers.tier3')}
                </TabsTrigger>
              </TabsList>
              <TabsContent value="tier1" className="mt-2">
                <Tier1RemapPanel item={selectedItem} layerMatchCount={layerMatchCount} />
              </TabsContent>
              <TabsContent value="tier2" className="mt-2">
                <Tier2TolerancePanel />
              </TabsContent>
              <TabsContent value="tier3" className="mt-2">
                <Tier3WallTypePanel item={selectedItem} />
              </TabsContent>
            </Tabs>
          </div>
        )}

        <SheetFooter className="shrink-0 flex-col items-stretch gap-2 border-t bg-muted p-4">
          {activeBlockedReason && (
            <Alert className="border-status-amber-border bg-status-amber-bg px-2.5 py-2 text-status-amber">
              <AlertCircle className="size-3.5 shrink-0" aria-hidden="true" />
              <AlertDescription className="text-xs text-status-amber">
                {activeBlockedReason}
              </AlertDescription>
            </Alert>
          )}
          <div className="flex flex-wrap items-center gap-2">
            <Button
              type="button"
              size="sm"
              variant="outline"
              disabled={isBuildSubmitting || resetMutation.isPending}
              onClick={() => resetMutation.mutate()}
              className="text-xs"
            >
              {t('preflight.resetOverrides')}
            </Button>
            {!isLoadingDiagnostics && !isDiagnosticsError && !needsValidation && (
              <Badge
                variant="secondary"
                data-testid="build-included-count"
                className="shrink-0 font-mono text-[11px] tabular-nums"
              >
                {totalScopeCount !== null
                  ? t('preflight.includedOfTotal', { included: includedCount, total: totalScopeCount })
                  : t('preflight.includedCount', { count: includedCount })}
              </Badge>
            )}
            <Button
              type="button"
              size="sm"
              variant="default"
              disabled={
                isBuildSubmitting ||
                isLoadingDiagnostics ||
                isRefreshingDiagnostics ||
                isScopeBlocked ||
                acceptSuggestionsMutation.isPending
              }
              onClick={handleAcceptAndBuild}
              className="flex-1 text-xs"
            >
              {hasCurrentBuildReview && buildReview?.outputExists && !buildReview.overwriteApproved && !overwriteApprovedForPath
                ? t('projectImport.changeOutput')
                : t('preflight.acceptAndBuild')}
            </Button>
          </div>
        </SheetFooter>
      </SheetContent>
    </Sheet>
  );
}
