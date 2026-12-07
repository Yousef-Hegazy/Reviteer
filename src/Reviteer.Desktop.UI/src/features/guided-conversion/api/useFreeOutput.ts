import { useQuery } from '@tanstack/react-query';
import { resolveFreeOutputPath, setPreviewOutputPath } from '@/features/project-import/api/previewSessionIpc';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';

export function fileNameOf(path: string): string {
  return path.split(/[/\\]/).pop() ?? path;
}

/** The output file Simplified will actually save to: the next free "Name (2).rvt" when the file already exists. */
export function useFreeOutput(outputPath: string) {
  return useQuery({
    queryKey: ['guided-free-output', outputPath],
    queryFn: () => resolveFreeOutputPath(outputPath),
    enabled: outputPath.length > 0,
    retry: false,
    staleTime: 0,
    gcTime: 0,
  });
}

/**
 * Checked again right before a build starts, so a file created in the meantime is never overwritten.
 * Re-points the preview at the free name without invalidating it (the output path is not a conversion input).
 */
export async function claimFreeOutput(outputPath: string): Promise<string> {
  const free = await resolveFreeOutputPath(outputPath);
  if (!free.renamed) return free.outputPath;
  await setPreviewOutputPath(free.outputPath);
  useProjectImportStore.getState().setOutputPath(free.outputPath, free.originalPath, false);
  return free.outputPath;
}
