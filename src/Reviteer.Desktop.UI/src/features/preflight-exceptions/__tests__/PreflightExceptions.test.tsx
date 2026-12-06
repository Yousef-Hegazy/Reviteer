import '@/shared/i18n/i18n';
import i18n from '@/shared/i18n/i18n';
import { DirectionProvider } from '@radix-ui/react-direction';
import { QueryClientProvider } from '@tanstack/react-query';
import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { AmberExceptionDrawer } from '@/features/preflight-exceptions/components/AmberExceptionDrawer';
import { useGuidedSession } from '@/features/guided-conversion/api/useGuidedQuestions';
import { useConversionMode } from '@/features/guided-conversion/store/useConversionMode';
import { buildFallbackPreflightSnapshot, PREFLIGHT_QUERY_KEY } from '@/features/preflight-exceptions/api/usePreflightExceptions';
import { PreflightStatusTrigger } from '@/features/preflight-exceptions/components/PreflightStatusTrigger';
import { usePreflightStore } from '@/features/preflight-exceptions/store/usePreflightStore';
import { DEFAULT_FIRM_PROFILES } from '@/features/project-import/api/presets';
import { buildConversionRequest, getConversionInputKey } from '@/features/project-import/api/projectImportIpc';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import { useBuildAuthorityStore } from '@/features/project-import/store/useBuildAuthorityStore';
import { useViewportStore } from '@/features/viewport-3d/store/useViewportStore';
import { photinoBridge } from '@/shared/bridge/photinoBridge';
import { createQueryClient } from '@/shared/query/queryClient';
import { useShellStore } from '@/shared/stores/useShellStore';

if (typeof globalThis.ResizeObserver === 'undefined') {
  globalThis.ResizeObserver = class ResizeObserver {
    observe() {}
    unobserve() {}
    disconnect() {}
  };
}

function renderPreflight(locale: 'en' | 'ar' = 'en', includeFurniture = false) {
  const client = createQueryClient();
  if (includeFurniture) {
    const snapshot = buildFallbackPreflightSnapshot();
    snapshot.items.push({...snapshot.items[0], id: 'furniture', elementId: 'chair', cadLayer: 'A-FURN', suggestedCategory: 'Ignore'});
    snapshot.amberCount++;
    client.setQueryData(PREFLIGHT_QUERY_KEY, snapshot);
  }
  const dir = locale === 'ar' ? 'rtl' : 'ltr';
  return render(
    <DirectionProvider dir={dir}>
      <QueryClientProvider client={client}>
        <div dir={dir}>
          <PreflightStatusTrigger />
          <AmberExceptionDrawer />
        </div>
      </QueryClientProvider>
    </DirectionProvider>,
  );
}

function localBuildReply(method: string, payload: unknown, jobId = 'job-preflight', partial = false) {
  const request = (payload ?? {}) as Record<string, unknown>;
  const intentId = String(request.intentId ?? 'intent-preflight');
  const revision = 11;
  const fingerprint = 'preflight-fingerprint-11';

  if (method === 'conversion.build.review') {
    return {
      intentId,
      revision,
      fingerprint,
      hasPartialContent: partial,
      outputExists: false,
      hasBuildApproval: false,
      overwriteApproved: false,
      partialExportApproved: false,
    };
  }
  if (method === 'conversion.build.approve' || method === 'conversion.build.partialExportConsent') {
    return {
      intentId,
      approvedRevision: revision,
      approvedFingerprint: fingerprint,
      overwriteApproved: request.overwriteExisting === true,
      partialExportApproved: method === 'conversion.build.partialExportConsent',
    };
  }
  if (method === 'conversion.build.startApproved') {
    return {
      intentId,
      jobId,
      status: 'Accepted',
      approvedRevision: revision,
      approvedFingerprint: fingerprint,
      deduplicated: false,
    };
  }
  if (method === 'conversion.build.status') {
    return {
      jobId,
      status: 'Completed',
      outcomeKind: partial ? 'Partial' : 'Succeeded',
      progressPercent: 100,
      currentStage: 'Complete',
      totalPlanned: 12,
      totalCreated: partial ? 11 : 12,
      totalSkipped: partial ? 1 : 0,
      committedCounts: [],
      outputAvailable: true,
      warnings: [],
      errors: [],
      warningsTruncated: false,
      errorsTruncated: false,
    };
  }
  return undefined;
}

describe('PreflightExceptions', () => {
  beforeEach(async () => {
    await i18n.changeLanguage('en');
    useShellStore.setState({ locale: 'en' });
    useProjectImportStore.setState({
      files: [],
      selectedProfileId: 'riyadh-villa-sbc1101',
      outputPath: 'output/Reviteer_Model.rvt',
      activeInputKey: null,
      validatedInputKey: null,
      validationRevision: 0,
      importRevision: 0,
      isStartingJob: false,
      jobId: null,
      jobStatus: 'idle',
      error: null,
    });
    usePreflightStore.getState().resetAll();
    usePreflightStore.setState({ drawerOpen: false, activeTier: 'tier1' });
    useViewportStore.setState({ selected: null, highlights: {}, ambiguousLayers: [] });
    useConversionMode.setState({ mode: 'advanced' });
    useGuidedSession.setState({
      intent: null,
      selections: {},
      reviewApprovalEvidence: null,
      runOperation: null,
      trackedBuildJobId: null,
    });
    useBuildAuthorityStore.getState().reset();
    vi.spyOn(photinoBridge, 'invoke').mockRejectedValue(new Error('browser fallback'));
  });

  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('opens the Sheet drawer from the traffic-light trigger and filters exceptions', async () => {
    renderPreflight('en');

    const trigger = await screen.findByRole('button', { name: /5 Exceptions/i });
    fireEvent.click(trigger);

    expect(await screen.findByText('Pre-Flight Exceptions')).toBeInTheDocument();
    expect(screen.getByRole('button', {name: /A-WALL-TEMP.*2 elements/})).toBeInTheDocument();
    expect(screen.getByRole('button', {name: /^S-COLS-MISC/})).toBeInTheDocument();
    expect(screen.queryByText('w5')).not.toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: /Ambiguous \(1\)/i }));
    expect(screen.getByRole('button', {name: /^S-COLS-MISC/})).toBeInTheDocument();
    expect(screen.queryByRole('button', {name: /A-WALL-TEMP/})).not.toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: /All \(5\)/i }));
    fireEvent.change(screen.getByPlaceholderText('Search layer or element ID...'), {
      target: { value: 'A-PARAPET' },
    });
    expect(screen.getByRole('button', {name: /^A-PARAPET/})).toBeInTheDocument();
    expect(screen.queryByRole('button', {name: /^S-COLS-MISC/})).not.toBeInTheDocument();
  });

  it('syncs row selection with viewport store and applies/resets Tier 1 overrides', async () => {
    usePreflightStore.setState({ drawerOpen: true });
    renderPreflight('en');

    fireEvent.click(await screen.findByRole('button', {name: /A-WALL-TEMP.*2 elements/}));
    const rowCell = await screen.findByText('w5');
    fireEvent.click(rowCell);
    expect(useViewportStore.getState().selected).toBe('w5');

    fireEvent.click(screen.getByRole('button', { name: 'Apply to Element' }));

    await waitFor(() => {
      expect(useViewportStore.getState().highlights.w5).toBe('green');
    });
    expect(screen.getByText('4 Amber')).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: 'Reset Overrides' }));
    await waitFor(() => {
      expect(useViewportStore.getState().highlights.w5).toBe('amber');
    });
    expect(screen.getByText('5 Amber')).toBeInTheDocument();
  });

  it('supports Tier 2 tolerance updates and Tier 3 wall type duplication', async () => {
    usePreflightStore.setState({ drawerOpen: true, activeTier: 'tier2' });
    renderPreflight('en');

    const templateInput = await screen.findByLabelText('Revit Template (.rte)');
    fireEvent.change(templateInput, { target: { value: 'Najdi_Custom.rte' } });
    expect(usePreflightStore.getState().tier2Settings.templatePath).toBe('Najdi_Custom.rte');

    await act(async () => {
      usePreflightStore.setState({ activeTier: 'tier3' });
    });
    fireEvent.click(await screen.findByRole('button', { name: 'Duplicate & Save to Profile' }));

    await waitFor(() => {
      expect(usePreflightStore.getState().duplicatedWallTypes).toHaveLength(1);
    });
    expect(screen.getByText(/Saved Reviteer_Wall_/i)).toBeInTheDocument();
  });

  it('bulk ignores suggested non-building layers', async () => {
    usePreflightStore.setState({drawerOpen: true});
    renderPreflight('en', true);
    expect(await screen.findByRole('button', {name: /^A-FURN/})).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', {name: /Exclude 1 non-building layers from Revit \(1 elements\)/i}));
    await waitFor(() => expect(screen.queryByRole('button', {name: /^A-FURN/})).not.toBeInTheDocument());
  });

  it('reports current semantic model counts across supported categories, keeps ambiguous layers highlighted, and allows intentional partial output', async () => {
    const startSpy = vi.fn<(payload: unknown) => void>();
    const initialSnapshot = buildFallbackPreflightSnapshot();
    initialSnapshot.items.push({
      ...initialSnapshot.items[0],
      id: 'furniture',
      elementId: 'chair',
      cadLayer: 'A-FURN',
      suggestedCategory: 'Ignore',
    });
    initialSnapshot.amberCount += 1;

    vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method, payload) => {
      if (method === 'profiles.list') {
        throw new Error("No browser mock registered for IPC method 'profiles.list'.");
      }
      if (method === 'preflight.getDiagnostics') return initialSnapshot;
      if (method === 'conversion.build.startApproved') startSpy(payload);
      const buildReply = localBuildReply(method, payload, 'job-partial', true);
      if (buildReply !== undefined) return buildReply;
      throw new Error('browser fallback');
    });

    const cadPath = 'D:/Downloads/Documents/Reviteer/Drawing-.dwg';
    const inputKey = JSON.stringify({
      cadPaths: [cadPath],
      profilePath: 'profiles/riyadh-villa-sbc1101.json',
      templatePath: 'templates/Starter_Metric.rte',
      outputPath: 'D:/Downloads/Documents/Reviteer/Drawing-.rvt',
      arabicCadNormalization: true,
    });
    const { useProjectImportStore } = await import('@/features/project-import/store/useProjectImportStore');
    useProjectImportStore.setState({
      files: [{
        id: `${cadPath.toLowerCase()}::1523415`,
        name: 'Drawing-.dwg',
        path: cadPath,
        sizeBytes: 1523415,
        kind: 'dwg',
        role: 'primary',
        status: 'ready',
      }],
      selectedProfileId: 'riyadh-villa-sbc1101',
      outputPath: 'D:/Downloads/Documents/Reviteer/Drawing-.rvt',
      validatedInputKey: inputKey,
      jobStatus: 'validated',
    });

    try {
      usePreflightStore.setState({ drawerOpen: true });
      renderPreflight('en');

      const scrollList = await screen.findByTestId('exceptions-scroll-list');
      expect(scrollList.className).toContain('overflow-y-auto');

      // Semantic model summary reflects previewFixture.semanticModel (12 total across supported categories)
      await waitFor(() => expect(screen.getAllByText('12 Ready').length).toBeGreaterThan(0));
      expect(screen.getByText('6 Walls')).toBeInTheDocument();
      expect(screen.getByText('1 Doors')).toBeInTheDocument();
      expect(screen.getByText('1 Windows')).toBeInTheDocument();
      expect(screen.getByText('1 Columns')).toBeInTheDocument();
      expect(screen.getByText('1 Floors')).toBeInTheDocument();
      expect(screen.getByText('2 Rooms')).toBeInTheDocument();

      // Ambiguous layer S-COLS-MISC is kept visible, listed under unknowns, and highlighted in viewport store
      expect(screen.getByText('Unknowns needing your choice')).toBeInTheDocument();
      expect(useViewportStore.getState().ambiguousLayers).toContain('S-COLS-MISC');
      expect(useViewportStore.getState().highlights['column-1']).toBe('amber');

      // Accepting suggested building-layer mappings maps Walls/Windows while keeping S-COLS-MISC & A-FURN visible
      fireEvent.click(screen.getByRole('button', { name: 'Accept Suggested Mappings' }));

      await waitFor(() => expect(screen.getByText('1 Exceptions')).toBeInTheDocument());
      expect(screen.getAllByText('12 Ready').length).toBeGreaterThan(0);
      expect(screen.getByRole('button', { name: /^S-COLS-MISC/ })).toBeInTheDocument();
      expect(screen.getByRole('button', { name: /^A-FURN/ })).toBeInTheDocument();

      // Intentional partial output succeeds even with unresolved ambiguous layer remaining
      fireEvent.click(screen.getByRole('button', { name: 'Accept & Build in Revit' }));
      await waitFor(() => expect(startSpy).toHaveBeenCalledTimes(1));
      await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    } finally {
      useProjectImportStore.setState({ files: [], validatedInputKey: null, jobStatus: 'idle' });
      useProjectImportStore.getState().resetProgress();
    }
  });

  it('renders Arabic RTL layout with left-anchored Sheet and logical classes', async () => {
    await i18n.changeLanguage('ar');
    useShellStore.setState({ locale: 'ar' });
    usePreflightStore.setState({ drawerOpen: true });
    renderPreflight('ar');

    expect(await screen.findByText('استثناءات ما قبل البناء')).toBeInTheDocument();
    const dialog = screen.getByRole('dialog');
    expect(dialog.className).toContain('left-0');
    expect(dialog.className).toContain('text-start');
    expect(screen.getByRole('button', { name: 'إغلاق' })).toBeInTheDocument();
    const searchInput = screen.getByPlaceholderText('بحث بالطبقة أو العنصر...');
    expect(searchInput.className).toContain('ps-8');

    await act(async () => {
      usePreflightStore.setState({ activeTier: 'tier2' });
    });
    const floorPlansSwitch = await screen.findByRole('switch', { name: 'المساقط الأفقية' });
    const thumb = floorPlansSwitch.querySelector('[data-slot="switch-thumb"]');
    expect(thumb?.className).toContain('rtl:data-[state=checked]:-translate-x-[calc(100%-2px)]');
  });

  it('shows selected plan region, excluded summary, missing categories, and allows restoring excluded regions', async () => {
    usePreflightStore.setState({ drawerOpen: true });
    const client = createQueryClient();
    const snapshot = buildFallbackPreflightSnapshot();
    snapshot.buildSummary = {
      levels: 2,
      walls: 10,
      doors: 0,
      windows: 0,
      columns: 4,
      floors: 0,
      rooms: 0,
      totalElements: 14,
      buildableGeometryCount: 14,
      missingCategories: ['Doors', 'Windows', 'Floors', 'Rooms'],
    };
    snapshot.readyCount = 14;
    snapshot.regions = [
      {
        id: 'region-1',
        boundsMm: { minX: 0, maxX: 20000, minY: 30000, maxY: 50000 },
        elementCount: 2,
        activeCount: 2,
        excludedCount: 0,
        status: 'active',
        elementIds: ['w5', 'w6'],
        layers: ['A-WALL-TEMP'],
        sampleText: 'GROUND FLOOR',
      },
      {
        id: 'region-2',
        boundsMm: { minX: 30000, maxX: 40000, minY: 0, maxY: 12000 },
        elementCount: 1,
        activeCount: 1,
        excludedCount: 0,
        status: 'active',
        elementIds: ['w4'],
        layers: ['A-PARAPET'],
        sampleText: 'ELEVATION',
      },
    ];
    client.setQueryData(PREFLIGHT_QUERY_KEY, snapshot);
    render(
      <DirectionProvider dir="ltr">
        <QueryClientProvider client={client}>
          <div dir="ltr">
            <PreflightStatusTrigger />
            <AmberExceptionDrawer />
          </div>
        </QueryClientProvider>
      </DirectionProvider>,
    );

    expect(await screen.findByText('2 separate drawing regions detected')).toBeInTheDocument();
    expect(screen.getByText('Missing: Doors, Windows, Floors, Rooms')).toBeInTheDocument();
    const keepOnlyButtons = screen.getAllByRole('button', { name: 'Keep Only This' });
    fireEvent.click(keepOnlyButtons[0]);

    await waitFor(() => expect(screen.queryByRole('button', { name: /^A-PARAPET/ })).not.toBeInTheDocument());
    expect(screen.getByRole('button', { name: /^A-WALL-TEMP/ })).toBeInTheDocument();
    expect(screen.getByText(/Selected plan: Region 1/i)).toBeInTheDocument();
    expect(screen.getByText('3 excluded')).toBeInTheDocument();
    expect(screen.getByText(/Partial output enabled/i)).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: 'Restore' }));
    await waitFor(() => expect(screen.queryByText(/Selected plan: Region 1/i)).not.toBeInTheDocument());
  });

  it('supports 4-region isolate/restore scope, separates focus from inclusion, preserves manual mappings, and blocks build until host ack', async () => {
    let resolveRestore: ((value: boolean) => void) | undefined;
    let restoreCalls = 0;
    const startSpy = vi.fn<(payload: unknown) => void>();
    let hostSnapshot: ReturnType<typeof buildFallbackPreflightSnapshot> | undefined;

    const makeSnapshot = (excludedRegionIds: Set<string>, manualMappedIds: Set<string>) => {
      const regions = [
        { id: 'region-1', boundsMm: { minX: 0, maxX: 20000, minY: 60000, maxY: 80000 }, elementCount: 2, elementIds: ['w5', 'w6'], layers: ['A-WALL-TEMP'] },
        { id: 'region-2', boundsMm: { minX: 0, maxX: 20000, minY: 40000, maxY: 55000 }, elementCount: 1, elementIds: ['window-1'], layers: ['A-GLAZ-CW'] },
        { id: 'region-3', boundsMm: { minX: 0, maxX: 20000, minY: 20000, maxY: 35000 }, elementCount: 1, elementIds: ['w4'], layers: ['A-PARAPET'] },
        { id: 'region-4', boundsMm: { minX: 30000, maxX: 40000, minY: 0, maxY: 12000 }, elementCount: 1, elementIds: ['column-1'], layers: ['S-COLS-MISC'] },
      ].map((r) => {
        const excluded = excludedRegionIds.has(r.id);
        return {
          ...r,
          activeCount: excluded ? 0 : r.elementCount,
          excludedCount: excluded ? r.elementCount : 0,
          status: (excluded ? 'excluded' : 'active') as 'excluded' | 'active',
        };
      });
      const baseItems = buildFallbackPreflightSnapshot().items.map((item) =>
        manualMappedIds.has(item.elementId)
          ? { ...item, severity: 'green' as const, reasonCode: 'READY' as const, suggestedCategory: 'Walls', resolved: true }
          : item,
      );
      const excludedElIds = new Set(regions.filter((r) => r.status === 'excluded').flatMap((r) => r.elementIds));
      const activeItems = baseItems.filter((i) => !excludedElIds.has(i.elementId));
      const activeRegions = regions.filter((r) => r.activeCount > 0);
      return {
        ...buildFallbackPreflightSnapshot(),
        readyCount: 12,
        amberCount: activeItems.filter((i) => i.severity === 'amber').length,
        redCount: 0,
        selectedRegionId: activeRegions.length === 1 ? activeRegions[0].id : null,
        items: activeItems,
        regions,
        excludedSummary: { elementCount: excludedElIds.size, layers: [], regionCount: regions.length - activeRegions.length },
      };
    };

    const excludedRegions = new Set<string>();
    const manualMappedIds = new Set<string>(['w4']);
    hostSnapshot = makeSnapshot(excludedRegions, manualMappedIds);

    vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method, payload) => {
      if (method === 'preflight.getDiagnostics') return hostSnapshot;
      if (method === 'preflight.excludeElements') {
        const ids = new Set(payload as string[]);
        for (const r of hostSnapshot!.regions ?? []) {
          if (r.elementIds.some((id) => ids.has(id))) excludedRegions.add(r.id);
        }
        hostSnapshot = makeSnapshot(excludedRegions, manualMappedIds);
        return true;
      }
      if (method === 'preflight.restoreElements') {
        restoreCalls += 1;
        const ids = new Set(payload as string[]);
        if (restoreCalls === 1) {
          await new Promise<boolean>((resolve) => {
            resolveRestore = resolve;
          });
        }
        for (const r of hostSnapshot!.regions ?? []) {
          if (r.elementIds.some((id) => ids.has(id))) excludedRegions.delete(r.id);
        }
        hostSnapshot = makeSnapshot(excludedRegions, manualMappedIds);
        return true;
      }
      if (method === 'conversion.build.startApproved') startSpy(payload);
      const buildReply = localBuildReply(method, payload, 'job-multi-region');
      if (buildReply !== undefined) return buildReply;
      throw new Error('browser fallback');
    });

    const cadPath = 'D:/cad/multi-region.dwg';
    const inputKey = JSON.stringify({
      cadPaths: [cadPath],
      profilePath: 'profiles/riyadh-villa-sbc1101.json',
      templatePath: 'templates/Starter_Metric.rte',
      outputPath: 'D:/cad/multi-region.rvt',
      arabicCadNormalization: true,
    });
    useProjectImportStore.setState({
      files: [{ id: `${cadPath}::1`, name: 'multi-region.dwg', path: cadPath, sizeBytes: 1, kind: 'dwg', role: 'primary', status: 'ready' }],
      selectedProfileId: 'riyadh-villa-sbc1101',
      outputPath: 'D:/cad/multi-region.rvt',
      validatedInputKey: inputKey,
      jobStatus: 'validated',
    });

    usePreflightStore.setState({ drawerOpen: true });
    renderPreflight('en');

    expect(await screen.findByText('4 separate drawing regions detected')).toBeInTheDocument();
    expect(screen.getByText('2 / 2 active')).toBeInTheDocument();
    expect(screen.getByTestId('build-included-count')).toHaveTextContent('5 / 5 included');

    // Focus Region 2 without altering export inclusion
    const region2Row = screen.getByTestId('region-row-region-2');
    const focusBtn = region2Row.querySelector('button')!;
    fireEvent.click(focusBtn);
    expect(useViewportStore.getState().focusedRegionId).toBe('region-2');
    expect(useViewportStore.getState().focusBounds).toEqual({ minX: 0, maxX: 20000, minZ: 40000, maxZ: 55000 });
    expect(screen.getByTestId('build-included-count')).toHaveTextContent('5 / 5 included');

    // Isolate Region 1 -> Regions 2, 3, 4 become excluded, focus stays untouched
    const keepOnlyButtons = screen.getAllByRole('button', { name: 'Keep Only This' });
    fireEvent.click(keepOnlyButtons[0]);
    await waitFor(() => expect(screen.getByTestId('build-included-count')).toHaveTextContent('2 / 5 included'));
    expect(useViewportStore.getState().focusedRegionId).toBe('region-2');

    // Restore Region 2 -> Build MUST be blocked until host acknowledges
    const restoreButtonsAfterIsolate = screen.getAllByRole('button', { name: 'Restore' });
    fireEvent.click(restoreButtonsAfterIsolate[0]);
    await waitFor(() => expect(resolveRestore).toBeDefined());
    const buildBtn = screen.getByRole('button', { name: 'Accept & Build in Revit' });
    expect(buildBtn).toBeDisabled();
    expect(screen.getByText(/Waiting for host confirmation/i)).toBeInTheDocument();

    // Host acknowledges Region 2 restore -> unblocked
    await act(async () => {
      resolveRestore?.(true);
    });
    await waitFor(() => expect(screen.getByTestId('build-included-count')).toHaveTextContent('3 / 5 included'));
    expect(buildBtn).not.toBeDisabled();

    // Restore Region 3, leave Region 4 excluded
    const restoreButtonsAfterR2 = screen.getAllByRole('button', { name: 'Restore' });
    fireEvent.click(restoreButtonsAfterR2[0]);
    await waitFor(() => expect(screen.getByTestId('build-included-count')).toHaveTextContent('4 / 5 included'));
    expect(screen.getByText(/Export scope: 3 \/ 4 regions included · 4 \/ 5 elements/i)).toBeInTheDocument();
    expect(screen.getByText('Excluded: Regions 4')).toBeInTheDocument();
    // Manual mapping on w4 (in region-3) was preserved (still green/READY, not amber)
    expect(hostSnapshot.items.find((i) => i.elementId === 'w4')?.reasonCode).toBe('READY');

    // Build succeeds with Regions 1, 2, 3 included and Region 4 excluded
    fireEvent.click(screen.getByRole('button', { name: 'Accept & Build in Revit' }));
    await waitFor(() => expect(startSpy).toHaveBeenCalledTimes(1));
  });

  it('keeps Build blocked when host rejects a pending scope change and renders multi-region scope in Arabic RTL', async () => {
    vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
      if (method === 'preflight.getDiagnostics') {
        return {
          ...buildFallbackPreflightSnapshot(),
          regions: [
            { id: 'region-1', boundsMm: { minX: 0, maxX: 10000, minY: 20000, maxY: 30000 }, elementCount: 2, activeCount: 2, excludedCount: 0, status: 'active', elementIds: ['w5', 'w6'], layers: ['A-WALL-TEMP'] },
            { id: 'region-2', boundsMm: { minX: 0, maxX: 10000, minY: 0, maxY: 10000 }, elementCount: 1, activeCount: 0, excludedCount: 1, status: 'excluded', elementIds: ['w4'], layers: ['A-PARAPET'] },
          ],
        };
      }
      if (method === 'preflight.restoreElements') {
        throw new Error('Host rejected restore');
      }
      throw new Error('browser fallback');
    });

    await i18n.changeLanguage('ar');
    useShellStore.setState({ locale: 'ar' });
    usePreflightStore.setState({ drawerOpen: true });
    renderPreflight('ar');

    expect(await screen.findByTestId('build-included-count')).toHaveTextContent('2 / 3 مشمول');
    fireEvent.click(screen.getByRole('button', { name: 'استعادة' }));

    await waitFor(() => expect(screen.getByText('Host rejected restore')).toBeInTheDocument());
    expect(screen.getByRole('button', { name: 'اعتماد والبناء في ريفيت' })).toBeDisabled();
  });

  it('distinguishes role-based exclusion from manual exclusion and offers Edit role instead of Restore', async () => {
    const cadPath = 'D:/cad/Drawing-.dwg';
    const files = [
      {
        id: 'cad-1',
        name: 'Drawing-.dwg',
        path: cadPath,
        sizeBytes: 1,
        kind: 'dwg' as const,
        role: 'primary' as const,
        cadRole: 'PrimaryPlan' as const,
        status: 'ready' as const,
      },
    ];
    const req = buildConversionRequest(files, DEFAULT_FIRM_PROFILES, 'riyadh-villa-sbc1101', 'D:/cad/Drawing-.rvt', true);
    const inputKey = getConversionInputKey(req);
    useProjectImportStore.setState({
      files,
      selectedProfileId: 'riyadh-villa-sbc1101',
      outputPath: 'D:/cad/Drawing-.rvt',
      validatedInputKey: inputKey,
      jobStatus: 'validated',
    });

    vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method) => {
      if (method === 'preflight.getDiagnostics') {
        return {
          ...buildFallbackPreflightSnapshot(),
          regions: [
            {
              id: 'region-1',
              boundsMm: { minX: 0, maxX: 20000, minY: 40000, maxY: 60000 },
              elementCount: 10,
              activeCount: 10,
              excludedCount: 0,
              status: 'active',
              exclusionKind: 'none',
              filePath: 'D:/cad/Drawing-.dwg',
              role: 'Storey',
              roleConfidence: 'Confident',
              elementIds: ['w1'],
              layers: ['WALLG'],
              sampleText: 'الدور الأرضي',
            },
            {
              id: 'region-2',
              boundsMm: { minX: 0, maxX: 20000, minY: 20000, maxY: 35000 },
              elementCount: 8,
              activeCount: 0,
              excludedCount: 8,
              status: 'excluded',
              exclusionKind: 'manual',
              filePath: 'D:/cad/Drawing-.dwg',
              role: 'Storey',
              roleConfidence: 'Confident',
              elementIds: ['w2'],
              layers: ['WALLG'],
              sampleText: 'الدور الأول',
            },
            {
              id: 'region-3',
              boundsMm: { minX: 30000, maxX: 40000, minY: 5000, maxY: 18000 },
              elementCount: 14,
              activeCount: 0,
              excludedCount: 14,
              status: 'excluded',
              exclusionKind: 'role',
              filePath: 'D:/cad/Drawing-.dwg',
              role: 'SectionElevation',
              roleConfidence: 'Confident',
              roleEvidence: "Elevation title 'الأرتفعات' with 13 non-plan lines.",
              elementIds: [],
              layers: ['HH', 'TEXT'],
              sampleText: 'الأرتفعات',
            },
            {
              id: 'region-4',
              boundsMm: { minX: 45000, maxX: 50000, minY: 5000, maxY: 10000 },
              elementCount: 5,
              activeCount: 5,
              excludedCount: 0,
              status: 'active',
              exclusionKind: 'none',
              filePath: 'D:/cad/Drawing-.dwg',
              role: 'Storey',
              roleConfidence: 'Uncertain',
              roleUncertaintyReason: 'No explicit floor title found; confirm before building.',
              elementIds: ['w3'],
              layers: ['HH'],
              sampleText: null,
            },
          ],
        };
      }
      throw new Error('browser fallback');
    });

    usePreflightStore.setState({ drawerOpen: true });
    renderPreflight('en');

    expect(await screen.findByTestId('uncertain-regions-warning')).toBeInTheDocument();

    const manualRow = screen.getByTestId('region-row-region-2');
    expect(manualRow).toHaveTextContent('Manually excluded');
    expect(manualRow.querySelector('button')?.parentElement).toHaveTextContent('Restore');

    const roleRow = screen.getByTestId('region-row-region-3');
    expect(roleRow).toHaveTextContent('Excluded by role: Section / Elevation');
    expect(roleRow).not.toHaveTextContent('Restore');
    const editButtons = Array.from(roleRow.querySelectorAll('button')).filter((b) => b.textContent === 'Edit role');
    expect(editButtons).toHaveLength(1);

    fireEvent.click(editButtons[0]);
    expect(useProjectImportStore.getState().editingCoordinationFileId).toBe('cad-1');
    expect(usePreflightStore.getState().drawerOpen).toBe(false);
  });

  it('rejects simplified build when inputs change during readiness check after clicking approval', async () => {
    const startSpy = vi.fn();
    let revitCalls = 0;
    let resolveSecondRevitCheck: ((value: { connected: boolean }) => void) | undefined;
    const prevExternal = window.external;
    Object.defineProperty(window, 'external', {
      configurable: true,
      value: { sendMessage: vi.fn() },
    });

    try {

    const files = [
      {
        id: 'cad-1',
        name: 'Drawing-.dwg',
        path: 'D:/cad/Drawing-.dwg',
        sizeBytes: 1,
        kind: 'dwg' as const,
        role: 'primary' as const,
        cadRole: 'PrimaryPlan' as const,
        status: 'ready' as const,
      },
    ];
    const req = buildConversionRequest(files, DEFAULT_FIRM_PROFILES, 'riyadh-villa-sbc1101', 'D:/cad/Drawing-.rvt', true);
    const inputKey = getConversionInputKey(req);

    vi.spyOn(photinoBridge, 'invoke').mockImplementation(async (method, payload) => {
      if (method === 'preflight.getDiagnostics') {
        return {
          ...buildFallbackPreflightSnapshot(),
          amberCount: 0,
          redCount: 0,
          readyCount: 2,
          items: buildFallbackPreflightSnapshot().items.slice(0, 2).map((item) => ({ ...item, severity: 'green' as const, reasonCode: 'READY' as const })),
        };
      }
      if (method === 'revit.status') {
        revitCalls += 1;
        if (revitCalls === 1) {
          return { connected: true, state: 'connected' };
        }
        return await new Promise<{ connected: boolean }>((resolve) => {
          resolveSecondRevitCheck = resolve;
        });
      }
      if (method === 'conversion.build.startApproved') {
        startSpy();
      }
      const buildReply = localBuildReply(method, payload, 'job-1');
      if (buildReply !== undefined) return buildReply;
      throw new Error('browser fallback');
    });

    useProjectImportStore.setState({
      files,
      selectedProfileId: 'riyadh-villa-sbc1101',
      outputPath: 'D:/cad/Drawing-.rvt',
      validationRevision: 3,
      importRevision: 3,
      validatedInputKey: inputKey,
      reviewedFingerprint: 'fp-approved-3',
      jobStatus: 'validated',
    });
    useConversionMode.setState({ mode: 'simplified' });
    useGuidedSession.setState({
      intent: {
        id: '00000000-0000-0000-0000-000000000084',
        revision: 3,
        provider: { providerKind: 'ManagedDeepSeek', modelId: 'deepseek-chat' },
        complete: true,
      },
      reviewApprovalEvidence: null,
    });

    usePreflightStore.setState({ drawerOpen: true });
    renderPreflight('en');

    const buildBtn = await screen.findByRole('button', { name: 'Accept & Build in Revit' });
    fireEvent.click(buildBtn);
    expect(revitCalls).toBe(1);
    expect(resolveSecondRevitCheck).toBeUndefined();
    expect(startSpy).not.toHaveBeenCalled();
    act(() => useGuidedSession.setState({
      reviewApprovalEvidence: {
        intentId: '00000000-0000-0000-0000-000000000084',
        previewRevision: 3,
        sequence: 2,
      },
    }));
    await waitFor(() => expect(buildBtn).not.toBeDisabled());
    fireEvent.click(buildBtn);

    await waitFor(() => expect(resolveSecondRevitCheck).toBeDefined());

    // Simulate editing the template/profile while the post-click readiness check is in flight
    act(() => {
      useProjectImportStore.getState().selectTemplate('D:/templates/Edited.rte');
    });

    await act(async () => {
      resolveSecondRevitCheck?.({ connected: true });
    });

    expect(startSpy).not.toHaveBeenCalled();
    await waitFor(() => {
      const alerts = screen.getAllByRole('alert');
      expect(alerts).toHaveLength(2);
      for (const alert of alerts) {
        expect(alert).toHaveTextContent('Validate the current CAD inputs and profile to inspect diagnostics.');
      }
    });
    } finally {
      Object.defineProperty(window, 'external', {
        configurable: true,
        value: prevExternal,
      });
    }
  });
});
