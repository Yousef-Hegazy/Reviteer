import { createQueuedCadFile } from '@/features/project-import/store/useProjectImportStore';
import type { QueuedCadFile } from '@/features/project-import/types';

export function toQueuedFiles(fileList: FileList | null): { valid: QueuedCadFile[]; rejected: number } {
  if (!fileList) {
    return { valid: [], rejected: 0 };
  }
  const valid: QueuedCadFile[] = [];
  let rejected = 0;

  for (const file of Array.from(fileList)) {
    const fileWithPath = file as File & { path?: string };
    const queued = createQueuedCadFile({
      name: file.name,
      path: fileWithPath.path && fileWithPath.path.length > 0 ? fileWithPath.path : file.name,
      sizeBytes: file.size,
    });
    if (queued) {
      valid.push(queued);
    } else {
      rejected += 1;
    }
  }

  return { valid, rejected };
}
