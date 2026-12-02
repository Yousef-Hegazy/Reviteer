import { beforeEach, describe, expect, it } from 'vitest';
import { usePreflightStore } from '@/features/preflight-exceptions/store/usePreflightStore';
import {
  createQueuedCadFile,
  parseCadKind,
  useProjectImportStore,
} from '@/features/project-import/store/useProjectImportStore';
import { useViewportStore } from '@/features/viewport-3d/store/useViewportStore';

describe('useProjectImportStore', () => {
  beforeEach(() => {
    usePreflightStore.getState().resetAll();
    useViewportStore.getState().clearPreviewState();
    useProjectImportStore.setState({
      activeTab: 'import',
      isCollapsed: false,
      isRulesSheetOpen: false,
      files: [],
      selectedProfileId: 'riyadh-villa-sbc1101',
      outputPath: 'output/Reviteer_Model.rvt',
      jobId: null,
      jobStatus: 'idle',
      percent: 0,
      stages: [
        { id: 'Ingestion', state: 'pending' },
        { id: 'Geometry', state: 'pending' },
        { id: 'Enrichment', state: 'pending' },
        { id: 'RevitBridge', state: 'pending' },
      ],
      warnings: [],
      error: null,
      elapsedMs: 0,
      startedAtMs: null,
      lastResult: null,
    });
  });

  it('validates CAD extensions and classifies XREF vs primary files', () => {
    expect(parseCadKind('Ground_Floor_Plan.dwg')).toBe('dwg');
    expect(parseCadKind('Site_Plan.DXF')).toBe('dxf');
    expect(parseCadKind('notes.pdf')).toBeNull();

    const primary = createQueuedCadFile({
      name: 'Ground_Floor_Plan.dwg',
      path: 'C:/cad/Ground_Floor_Plan.dwg',
      sizeBytes: 4200,
    });
    const xref = createQueuedCadFile({
      name: 'XREF_Structural_Grid.dwg',
      path: 'C:/cad/XREF_Structural_Grid.dwg',
      sizeBytes: 1100,
    });

    expect(primary?.role).toBe('primary');
    expect(primary?.status).toBe('ready');
    expect(xref?.role).toBe('xref');
    expect(xref?.status).toBe('xref');
  });

  it('deduplicates queued files by path and derives output path from primary file', () => {
    const store = useProjectImportStore.getState();
    const first = createQueuedCadFile({
      name: 'Ground_Floor_Plan.dwg',
      path: 'C:/cad/Ground_Floor_Plan.dwg',
      sizeBytes: 4200,
    })!;
    const duplicate = createQueuedCadFile({
      name: 'Ground_Floor_Plan.dwg',
      path: 'c:/cad/ground_floor_plan.dwg',
      sizeBytes: 4200,
    })!;

    store.addFiles([first, duplicate]);
    expect(useProjectImportStore.getState().files).toHaveLength(1);
    expect(useProjectImportStore.getState().outputPath).toBe('c:/cad/Ground_Floor_Plan.rvt');

    store.removeFile(first.id);
    expect(useProjectImportStore.getState().files).toHaveLength(0);
    expect(useProjectImportStore.getState().outputPath).toBe('output/Reviteer_Model.rvt');
  });

  it('transitions stages and deduplicates warnings across conversion poll snapshots', () => {
    const store = useProjectImportStore.getState();
    store.startJob('job-1', 1000);

    expect(useProjectImportStore.getState().jobStatus).toBe('running');
    expect(useProjectImportStore.getState().stages[0].state).toBe('running');

    store.applyPollSnapshot(
      {
        id: 'job-1',
        status: 'running',
        progress: [
          { stage: 'Ingestion', percent: 0 },
          { stage: 'Geometry', percent: 25 },
          { stage: 'Enrichment', percent: 50 },
        ],
        result: null,
        error: null,
      },
      4000,
    );

    let state = useProjectImportStore.getState();
    expect(state.percent).toBe(50);
    expect(state.elapsedMs).toBe(3000);
    expect(state.stages[0].state).toBe('completed');
    expect(state.stages[1].state).toBe('completed');
    expect(state.stages[2].state).toBe('running');
    expect(state.stages[3].state).toBe('pending');

    store.applyPollSnapshot(
      {
        id: 'job-1',
        status: 'completed',
        progress: [
          { stage: 'RevitBridge', percent: 75 },
          { stage: 'Complete', percent: 100 },
        ],
        result: {
          build: {
            succeeded: true,
            outputRvtPath: 'output/Ground_Floor_Plan.rvt',
            outcome: 'Usable',
            passes: [],
            warnings: ['Unmapped layer: A-HATCH'],
            errors: [],
            elapsedMs: 900,
          },
          warnings: ['Unmapped layer: A-HATCH', '2 CAD hatch layers defaulted'],
        },
        error: null,
      },
      7000,
    );

    state = useProjectImportStore.getState();
    expect(state.jobId).toBeNull();
    expect(state.jobStatus).toBe('completed');
    expect(state.percent).toBe(100);
    expect(state.stages[2].state).toBe('warning');
    expect(state.stages[3].state).toBe('completed');
    expect(state.warnings).toEqual([
      'Unmapped layer: A-HATCH',
      '2 CAD hatch layers defaulted',
    ]);
  });

  it('handles validation and cancellation transitions and clears stale validation on input changes', () => {
    const store = useProjectImportStore.getState();
    store.startValidation('input-1');
    expect(useProjectImportStore.getState().jobStatus).toBe('validating');
    expect(useProjectImportStore.getState().runMode).toBe('validation');

    store.finishValidation({
      valid: true,
      warnings: ['Check exterior wall thickness'],
      errors: [],
    }, 'input-1');
    expect(useProjectImportStore.getState().jobStatus).toBe('validated');
    expect(useProjectImportStore.getState().runMode).toBe('validation');
    expect(useProjectImportStore.getState().percent).toBe(75);
    expect(useProjectImportStore.getState().validatedInputKey).toBe('input-1');
    expect(useProjectImportStore.getState().warnings).toEqual(['Check exterior wall thickness']);

    store.selectProfile('ksa-commercial-metric');
    expect(useProjectImportStore.getState().jobStatus).toBe('idle');
    expect(useProjectImportStore.getState().validatedInputKey).toBeNull();
    expect(useProjectImportStore.getState().warnings).toEqual([]);

    store.startJob('job-cancel', 100);
    store.markCancelled();
    expect(useProjectImportStore.getState().jobStatus).toBe('cancelled');
    expect(useProjectImportStore.getState().jobId).toBeNull();
  });

  it('clears selection, temporary Tier 1 mappings, and validation state on remove while preserving Tier 2 & Tier 3 settings', () => {
    const store = useProjectImportStore.getState();
    const file = createQueuedCadFile({
      name: 'Drawing-.dwg',
      path: 'D:/Downloads/Documents/Reviteer/Drawing-.dwg',
      sizeBytes: 1523415,
    })!;

    store.addFiles([file]);
    store.startValidation('input-drawing');
    store.finishValidation({ valid: true, warnings: ['Unmapped layer: A-WALL'], errors: [] }, 'input-drawing');

    useViewportStore.getState().select('w-1');
    useViewportStore.getState().setHighlight('w-1', 'amber');
    usePreflightStore.getState().recordOverride(
      {
        elementId: 'w-1',
        cadLayer: 'A-WALL',
        applyToLayer: true,
        category: 'Walls',
        family: 'Basic Wall: Exterior 200mm',
        levelName: 'Level 1',
        heightMm: 3000,
        sillMm: 0,
      },
      ['w-1'],
    );
    usePreflightStore.getState().updateTier2Settings({ gapHealingToleranceMm: 35 });
    usePreflightStore.getState().recordWallTypeDuplication({
      sourceWallType: 'Basic Wall: Exterior 200mm',
      newWallTypeName: 'Reviteer_Wall_250mm',
      thicknessMm: 250,
      profileName: 'Riyadh Najdi Studio',
    });

    const revBeforeRemove = useProjectImportStore.getState().validationRevision;
    store.removeFile(file.id);

    const next = useProjectImportStore.getState();
    expect(next.files).toHaveLength(0);
    expect(next.jobStatus).toBe('idle');
    expect(next.warnings).toEqual([]);
    expect(next.validatedInputKey).toBeNull();
    expect(next.validationRevision).toBeGreaterThan(revBeforeRemove);
    expect(useViewportStore.getState().selected).toBeNull();
    expect(useViewportStore.getState().highlights).toEqual({});
    expect(usePreflightStore.getState().overridesByElementId).toEqual({});
    expect(usePreflightStore.getState().tier2Settings.gapHealingToleranceMm).toBe(35);
    expect(usePreflightStore.getState().duplicatedWallTypes).toHaveLength(1);

    // Late validation response for old revision must not repopulate
    store.finishValidation({ valid: true, warnings: ['Stale warning'], errors: [] }, 'input-drawing', revBeforeRemove);
    expect(useProjectImportStore.getState().jobStatus).toBe('idle');
    expect(useProjectImportStore.getState().warnings).toEqual([]);
  });

  it('invalidates in-flight validation on file/profile changes and locks inputs while a build is running', () => {
    const store = useProjectImportStore.getState();
    const file = createQueuedCadFile({
      name: 'Drawing-.dwg',
      path: 'C:/cad/Drawing-.dwg',
      sizeBytes: 1500,
    })!;

    store.addFiles([file]);
    store.startValidation('input-1');
    const validatingRev = useProjectImportStore.getState().validationRevision;

    store.selectProfile('ksa-commercial-metric');
    expect(useProjectImportStore.getState().jobStatus).toBe('idle');
    expect(useProjectImportStore.getState().validationRevision).toBeGreaterThan(validatingRev);
    store.finishValidation({ valid: true, warnings: ['Old profile warning'], errors: [] }, 'input-1', validatingRev);
    expect(useProjectImportStore.getState().jobStatus).toBe('idle');

    // While a build is running, file/profile mutations are ignored and late polls for other jobs are ignored
    store.startJob('job-active', 100);
    store.removeFile(file.id);
    store.selectProfile('riyadh-villa-sbc1101');
    expect(useProjectImportStore.getState().files).toHaveLength(1);
    expect(useProjectImportStore.getState().selectedProfileId).toBe('ksa-commercial-metric');

    store.applyPollSnapshot({
      id: 'job-stale',
      status: 'completed',
      progress: [{ stage: 'Complete', percent: 100 }],
      result: null,
      error: null,
    });
    expect(useProjectImportStore.getState().jobStatus).toBe('running');
    expect(useProjectImportStore.getState().jobId).toBe('job-active');

    store.markCancelled();
    store.applyPollSnapshot({
      id: 'job-active',
      status: 'completed',
      progress: [{ stage: 'Complete', percent: 100 }],
      result: null,
      error: null,
    });
    expect(useProjectImportStore.getState().jobStatus).toBe('cancelled');
  });

  it('marks RevitBridge stage as warning when build outcome is Partial', () => {
    const store = useProjectImportStore.getState();
    store.startJob('job-partial', 100);
    store.applyPollSnapshot({
      id: 'job-partial',
      status: 'completed',
      progress: [{ stage: 'Complete', percent: 100 }],
      result: {
        build: {
          succeeded: true,
          outputRvtPath: 'C:/out/model.rvt',
          outcome: 'Partial',
          passes: [
            { passName: 'Walls', plannedCount: 10, createdCount: 10, skippedCount: 0, elapsedMs: 12, warnings: [], errors: [] },
            { passName: 'Columns', plannedCount: 64, createdCount: 0, skippedCount: 64, elapsedMs: 5, warnings: ['Missing column family'], errors: [] },
          ],
          warnings: ['Missing column family'],
          errors: [],
          elapsedMs: 25,
        },
        warnings: [],
      },
      error: null,
    });
    const next = useProjectImportStore.getState();
    expect(next.jobStatus).toBe('completed');
    expect(next.stages.find((s) => s.id === 'RevitBridge')?.state).toBe('warning');
    expect(next.lastResult?.build.outcome).toBe('Partial');
  });

  it('transitions to unknown outcome when poll reports timeout or disconnect after dispatch', () => {
    const store = useProjectImportStore.getState();
    store.startJob('job-unknown', 100);
    store.applyPollSnapshot({
      id: 'job-unknown',
      status: 'unknown',
      outcomeKind: 'unknown',
      outputFileExistsOnDisk: true,
      progress: [{ stage: 'RevitBridge', percent: 75 }],
      result: null,
      error: 'REVIT_OUTCOME_TIMEOUT',
    });
    const next = useProjectImportStore.getState();
    expect(next.jobStatus).toBe('unknown');
    expect(next.outcomeKind).toBe('unknown');
    expect(next.outputFileExistsOnDisk).toBe(true);
    expect(next.jobId).toBeNull();
    expect(next.stages.find((s) => s.id === 'RevitBridge')?.state).toBe('warning');
  });

  it('clears preview, focused region, temporary mappings, and pending scope on Output path change while preserving Tier 2 and Tier 3', () => {
    const store = useProjectImportStore.getState();
    const file = createQueuedCadFile({
      name: 'Drawing-.dwg',
      path: 'D:/Downloads/Documents/Reviteer/Drawing-.dwg',
      sizeBytes: 1523415,
    })!;

    store.addFiles([file]);
    store.startValidation('input-out-1');
    store.finishValidation({ valid: true, warnings: ['Unmapped layer: HH'], errors: [] }, 'input-out-1');

    useViewportStore.getState().select('w-1');
    useViewportStore.getState().focusRegion({ id: 'region-1', boundsMm: { minX: 0, maxX: 10000, minY: 0, maxY: 10000 } });
    usePreflightStore.getState().beginScopeChange();
    usePreflightStore.getState().updateTier2Settings({ gapHealingToleranceMm: 40 });
    usePreflightStore.getState().recordWallTypeDuplication({
      sourceWallType: 'Basic Wall: Exterior 200mm',
      newWallTypeName: 'Reviteer_Wall_250mm',
      thicknessMm: 250,
      profileName: 'Metric residential',
    });

    const prevRev = useProjectImportStore.getState().validationRevision;
    const prevImportRev = useProjectImportStore.getState().importRevision;
    store.setOutputPath('D:/out/Drawing-_test.rvt', null);

    const next = useProjectImportStore.getState();
    expect(next.outputPath).toBe('D:/out/Drawing-_test.rvt');
    expect(next.jobStatus).toBe('idle');
    expect(next.validatedInputKey).toBeNull();
    expect(next.warnings).toEqual([]);
    expect(next.validationRevision).toBeGreaterThan(prevRev);
    expect(next.importRevision).toBeGreaterThan(prevImportRev);
    expect(useViewportStore.getState().selected).toBeNull();
    expect(useViewportStore.getState().focusedRegionId).toBeNull();
    expect(useViewportStore.getState().focusBounds).toBeNull();
    expect(usePreflightStore.getState().pendingScopeChanges).toBe(0);
    expect(usePreflightStore.getState().scopeSyncError).toBeNull();
    expect(usePreflightStore.getState().tier2Settings.gapHealingToleranceMm).toBe(40);
    expect(usePreflightStore.getState().duplicatedWallTypes).toHaveLength(1);
  });

  it('closes file-bound drawers and resets selection/counts on remove-last while preserving firm preferences', () => {
    const store = useProjectImportStore.getState();
    const file = createQueuedCadFile({
      name: 'Drawing-.dwg',
      path: 'C:/cad/Drawing-.dwg',
      sizeBytes: 1500,
    })!;

    store.selectProfile('ksa-commercial-metric');
    store.setRulesSheetOpen(true);
    usePreflightStore.getState().updateTier2Settings({ gapHealingToleranceMm: 35 });
    usePreflightStore.getState().recordWallTypeDuplication({
      sourceWallType: 'Generic - 200mm',
      newWallTypeName: 'Wall-350',
      thicknessMm: 350,
      profileName: 'KSA Commercial',
    });

    store.addFiles([file]);
    store.setEditingCoordinationFileId(file.id);
    store.startValidation('input-last');
    store.finishValidation({ valid: true, warnings: ['Unmapped layer: A'], errors: [], revision: 12 }, 'input-last');
    useViewportStore.getState().select('wall-1');
    useViewportStore.getState().setHighlights({ 'wall-1': 'amber' });
    usePreflightStore.getState().setDrawerOpen(true);

    store.removeFile(file.id);

    const next = useProjectImportStore.getState();
    expect(next.files).toEqual([]);
    expect(next.jobStatus).toBe('idle');
    expect(next.validatedInputKey).toBeNull();
    expect(next.hostPreviewRevision).toBeNull();
    expect(next.editingCoordinationFileId).toBeNull();
    expect(next.warnings).toEqual([]);
    expect(usePreflightStore.getState().drawerOpen).toBe(false);
    expect(useViewportStore.getState().selected).toBeNull();
    expect(useViewportStore.getState().highlights).toEqual({});

    // Firm preferences must be preserved
    expect(next.selectedProfileId).toBe('ksa-commercial-metric');
    expect(next.isRulesSheetOpen).toBe(true);
    expect(usePreflightStore.getState().tier2Settings.gapHealingToleranceMm).toBe(35);
    expect(usePreflightStore.getState().duplicatedWallTypes).toHaveLength(1);
  });
});
