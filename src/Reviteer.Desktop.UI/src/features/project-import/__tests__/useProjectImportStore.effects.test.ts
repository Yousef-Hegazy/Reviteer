import { beforeEach, describe, expect, it, vi } from 'vitest';
import { clearConversionPreview } from '@/features/project-import/api/previewSessionIpc';
import { createQueuedCadFile, useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';

vi.mock('@/features/project-import/api/previewSessionIpc', () => ({
  clearConversionPreview: vi.fn(() => Promise.resolve()),
}));

const file = () => createQueuedCadFile({ name: 'Plan.dwg', path: 'C:\\cad\\Plan.dwg', sizeBytes: 10 })!;

describe('useProjectImportStore side effects (FE-32)', () => {
  beforeEach(() => {
    vi.mocked(clearConversionPreview).mockClear();
    useProjectImportStore.getState().resetProgress();
    useProjectImportStore.setState({ files: [], outputPath: 'output/Reviteer_Model.rvt' });
    vi.mocked(clearConversionPreview).mockClear();
  });

  it('runs the host IPC call only after the state update has been applied', () => {
    useProjectImportStore.getState().addFiles([file()]);
    useProjectImportStore.setState({ jobStatus: 'validated' });
    vi.mocked(clearConversionPreview).mockClear();

    const callsSeenInsideSet: number[] = [];
    const unsubscribe = useProjectImportStore.subscribe((state, prev) => {
      if (state.importRevision !== prev.importRevision) {
        callsSeenInsideSet.push(vi.mocked(clearConversionPreview).mock.calls.length);
      }
    });
    useProjectImportStore.getState().setRequireCoordinateAlignment(true);
    unsubscribe();

    expect(callsSeenInsideSet).toEqual([0]);
    expect(clearConversionPreview).toHaveBeenCalledTimes(1);
  });

  it('does not call the host when a guarded action is a no-op', () => {
    useProjectImportStore.setState({ files: [file()], jobStatus: 'running' });
    useProjectImportStore.getState().removeFile(file().id);
    useProjectImportStore.getState().selectTemplate('x.rte');
    expect(clearConversionPreview).not.toHaveBeenCalled();
  });
});
