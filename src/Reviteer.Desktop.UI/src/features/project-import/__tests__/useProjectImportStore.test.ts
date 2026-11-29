import { beforeEach, describe, expect, it } from 'vitest';
import {
  createQueuedCadFile,
  parseCadKind,
  useProjectImportStore,
} from '@/features/project-import/store/useProjectImportStore';

describe('useProjectImportStore', () => {
  beforeEach(() => {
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
    expect(useProjectImportStore.getState().outputPath).toBe('output/Ground_Floor_Plan.rvt');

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

  it('handles validation and cancellation transitions', () => {
    const store = useProjectImportStore.getState();
    store.startValidation();
    expect(useProjectImportStore.getState().jobStatus).toBe('validating');

    store.finishValidation({
      valid: true,
      warnings: ['Check exterior wall thickness'],
      errors: [],
    });
    expect(useProjectImportStore.getState().jobStatus).toBe('completed');
    expect(useProjectImportStore.getState().warnings).toEqual(['Check exterior wall thickness']);

    store.startJob('job-cancel', 100);
    store.markCancelled();
    expect(useProjectImportStore.getState().jobStatus).toBe('cancelled');
    expect(useProjectImportStore.getState().jobId).toBeNull();
  });
});
