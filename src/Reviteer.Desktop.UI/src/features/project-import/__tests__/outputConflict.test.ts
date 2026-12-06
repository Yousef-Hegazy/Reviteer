import { beforeEach, describe, expect, it } from 'vitest';
import {
  createQueuedCadFile,
  useProjectImportStore,
} from '@/features/project-import/store/useProjectImportStore';

describe('output conflict state (CORE-01)', () => {
  beforeEach(() => {
    useProjectImportStore.setState(useProjectImportStore.getInitialState(), true);
  });

  it('keeps the stable host name and flags an existing output instead of renaming', () => {
    const file = createQueuedCadFile({
      name: 'plan.dxf',
      path: 'C:/cad/plan.dxf',
      sizeBytes: 10,
      suggestedOutputPath: 'C:/cad/plan.rvt',
      autoRenamedFrom: null,
      outputExists: true,
    });
    useProjectImportStore.getState().addFiles([file!]);
    const state = useProjectImportStore.getState();
    expect(state.outputPath).toBe('C:/cad/plan.rvt');
    expect(state.outputExists).toBe(true);
    expect(state.overwriteApprovedPath).toBeNull();
  });

  it('approves overwrite for the current path only and resets when the path changes', () => {
    useProjectImportStore.getState().setOutputPath('C:/cad/plan.rvt', null, true);
    useProjectImportStore.getState().approveOverwrite();
    expect(useProjectImportStore.getState().overwriteApprovedPath).toBe('C:/cad/plan.rvt');
    useProjectImportStore.getState().setOutputPath('C:/cad/plan_reviteer.rvt', 'C:/cad/plan.rvt', false);
    const state = useProjectImportStore.getState();
    expect(state.overwriteApprovedPath).toBeNull();
    expect(state.outputExists).toBe(false);
  });
});
