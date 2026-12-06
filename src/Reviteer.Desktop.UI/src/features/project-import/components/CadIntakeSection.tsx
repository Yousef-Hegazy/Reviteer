import { useEffect, useRef, useState, type ChangeEvent, type DragEvent } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { FileCode2, FolderOpen, GitBranch, SlidersHorizontal, UploadCloud, X } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { toast } from 'sonner';
import {
  cancelPreviewAndDiagnosticsQueries,
  PREFLIGHT_QUERY_KEY,
} from '@/features/preflight-exceptions/api/usePreflightExceptions';
import {
  useBrowseCadMutation,
  useBrowseOutputMutation,
  useSaveAsNewOutputMutation,
} from '@/features/project-import/api/useConversionPipeline';
import { OutputPickerErrorAlert } from '@/features/project-import/components/OutputPickerErrorAlert';
import {
  createQueuedCadFile,
  useProjectImportStore,
} from '@/features/project-import/store/useProjectImportStore';
import type { QueuedCadFile } from '@/features/project-import/types';
import { VIEWPORT_PREVIEW_QUERY_KEY } from '@/features/viewport-3d/api/useViewportModelQuery';
import { Badge } from '@/shared/ui/badge';
import { Button } from '@/shared/ui/button';
import { cn } from '@/shared/ui/cn';
import { isNativeHost } from '@/shared/bridge/photinoBridge';

function formatFileSize(bytes: number): string {
  if (bytes < 1024) {
    return `${bytes} B`;
  }
  const kb = bytes / 1024;
  if (kb < 1024) {
    return `${kb.toFixed(0)} KB`;
  }
  return `${(kb / 1024).toFixed(1)} MB`;
}

function toQueuedFiles(fileList: FileList | null): { valid: QueuedCadFile[]; rejected: number } {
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

function splitOutputPath(path: string): { name: string; folder: string } {
  const index = Math.max(path.lastIndexOf('/'), path.lastIndexOf('\\'));
  return index < 0 ? { name: path, folder: '' } : { name: path.slice(index + 1), folder: path.slice(0, index) };
}

export function CadIntakeSection() {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const files = useProjectImportStore((s) => s.files);
  const outputPath = useProjectImportStore((s) => s.outputPath);
  const autoRenamedFrom = useProjectImportStore((s) => s.autoRenamedFrom);
  const outputExists = useProjectImportStore((s) => s.outputExists);
  const overwriteApprovedPath = useProjectImportStore((s) => s.overwriteApprovedPath);
  const approveOverwrite = useProjectImportStore((s) => s.approveOverwrite);
  const jobStatus = useProjectImportStore((s) => s.jobStatus);
  const isStartingJob = useProjectImportStore((s) => s.isStartingJob);
  const addFiles = useProjectImportStore((s) => s.addFiles);
  const removeFile = useProjectImportStore((s) => s.removeFile);
  const setEditingCoordinationFileId = useProjectImportStore((s) => s.setEditingCoordinationFileId);

  const browseMutation = useBrowseCadMutation();
  const browseOutputMutation = useBrowseOutputMutation();
  const saveAsNewMutation = useSaveAsNewOutputMutation();
  const resetBrowseOutput = browseOutputMutation.reset;
  const fileInputRef = useRef<HTMLInputElement>(null);
  const [isDragging, setIsDragging] = useState(false);

  useEffect(() => {
    resetBrowseOutput();
  }, [outputPath, resetBrowseOutput]);

  const isBusy = jobStatus === 'running' || jobStatus === 'validating' || isStartingJob;

  const handleRemoveFile = (id: string) => {
    cancelPreviewAndDiagnosticsQueries(queryClient);
    queryClient.removeQueries({ queryKey: PREFLIGHT_QUERY_KEY });
    queryClient.removeQueries({ queryKey: VIEWPORT_PREVIEW_QUERY_KEY });
    removeFile(id);
  };

  const handleIncomingFiles = (fileList: FileList | null) => {
    const { valid, rejected } = toQueuedFiles(fileList);
    if (valid.length > 0) {
      addFiles(valid);
    }
    if (rejected > 0) {
      toast.warning(t('projectImport.unsupportedFormat'));
    }
  };

  const handleDragOver = (event: DragEvent<HTMLDivElement>) => {
    event.preventDefault();
    if (!isBusy) {
      setIsDragging(true);
    }
  };

  const handleDragLeave = (event: DragEvent<HTMLDivElement>) => {
    event.preventDefault();
    setIsDragging(false);
  };

  const handleDrop = (event: DragEvent<HTMLDivElement>) => {
    event.preventDefault();
    setIsDragging(false);
    if (!isBusy && !isNativeHost()) {
      handleIncomingFiles(event.dataTransfer.files);
    } else if (!isBusy) {
      void handleBrowseClick();
    }
  };

  const handleInputChange = (event: ChangeEvent<HTMLInputElement>) => {
    handleIncomingFiles(event.target.files);
    event.target.value = '';
  };

  const handleBrowseClick = async () => {
    try {
      const hostFiles = await browseMutation.mutateAsync();
      if (hostFiles === null) {
        fileInputRef.current?.click();
      }
    } catch (error) {
      toast.error(error instanceof Error ? error.message : t('projectImport.unsupportedFormat'));
    }
  };

  return (
    <section className="space-y-2" aria-label={t('projectImport.intakeTitle')}>
      <div className="flex items-center justify-between gap-2">
        <div className="flex items-center gap-1.5">
          <FileCode2 className="size-4 text-primary" aria-hidden="true" />
          <h2 className="text-sm font-semibold tracking-tight text-foreground">
            {t('projectImport.intakeTitle')}
          </h2>
        </div>
        <Badge variant="secondary" className="rounded-sm font-mono font-normal text-muted-foreground">
          {t('projectImport.supportedFormats')}
        </Badge>
      </div>

      <div
        onDragOver={handleDragOver}
        onDragLeave={handleDragLeave}
        onDrop={handleDrop}
        data-testid="cad-dropzone"
        className={cn(
          'flex items-center justify-between gap-2 rounded-md border border-dashed px-3 py-2.5 transition-colors',
          isDragging ? 'border-primary bg-accent' : 'border-border bg-muted',
        )}
      >
        <div className="flex min-w-0 items-center gap-2.5">
          <div className="flex size-7 shrink-0 items-center justify-center rounded-full bg-card text-primary">
            <UploadCloud className="size-4" aria-hidden="true" />
          </div>
          <div className="min-w-0">
            <p className="truncate text-xs font-medium text-foreground">
              {t('projectImport.dropTitle')}
            </p>
            <p className="truncate text-xs text-muted-foreground">
              {t('projectImport.dropSubtitle')}
            </p>
          </div>
        </div>

        <input
          ref={fileInputRef}
          type="file"
          accept=".dwg,.dxf"
          multiple
          className="hidden"
          onChange={handleInputChange}
          aria-label={t('projectImport.browse')}
        />

        <Button
          type="button"
          variant="outline"
          size="xs"
          disabled={isBusy || browseMutation.isPending}
          onClick={() => void handleBrowseClick()}
        >
          <FolderOpen className="size-3" aria-hidden="true" />
          <span>{t('projectImport.browse')}</span>
        </Button>
      </div>

      {files.length > 0 && (
        <ul className="space-y-1.5" aria-label={t('projectImport.queuedFiles')}>
          {files.map((file) => (
            <li
              key={file.id}
              className="space-y-1.5 rounded-md border border-border bg-muted px-2.5 py-2"
            >
              <div className="flex items-center justify-between gap-2">
                <div className="flex min-w-0 items-center gap-2">
                  {file.role === 'xref' ? (
                    <GitBranch className="size-3.5 shrink-0 text-status-amber" aria-hidden="true" />
                  ) : (
                    <FileCode2 className="size-3.5 shrink-0 text-primary" aria-hidden="true" />
                  )}
                  <div className="min-w-0">
                    <p className="truncate text-xs font-medium text-foreground">{file.name}</p>
                    <p className="truncate font-mono text-xs tabular-nums text-muted-foreground">
                      {formatFileSize(file.sizeBytes)}
                      {file.detail ? ` · ${file.detail}` : ''}
                    </p>
                  </div>
                </div>

                <Button
                  type="button"
                  variant="ghost"
                  size="icon-xs"
                  disabled={isBusy}
                  onClick={() => handleRemoveFile(file.id)}
                  aria-label={t('projectImport.removeFile', { name: file.name })}
                >
                  <X className="size-3" />
                </Button>
              </div>

              <div className="flex flex-wrap items-center justify-between gap-1.5 ps-5">
                {file.status === 'xref' ? (
                  <Badge
                    variant="outline"
                    className="rounded-sm border-status-amber-border bg-status-amber-bg font-mono text-status-amber"
                  >
                    {t('projectImport.statusXref')}
                  </Badge>
                ) : (
                  <Badge className="rounded-sm bg-status-green font-mono text-primary-foreground">
                    {t('projectImport.statusReady')}
                  </Badge>
                )}

                <Button
                  type="button"
                  variant="outline"
                  size="xs"
                  disabled={isBusy}
                  onClick={() => setEditingCoordinationFileId(file.id)}
                  aria-label={t('projectImport.coordination.configureFile', { name: file.name })}
                >
                  <SlidersHorizontal className="size-3 shrink-0" aria-hidden="true" />
                  <span>{t('projectImport.coordination.configure')}</span>
                </Button>
              </div>
            </li>
          ))}
        </ul>
      )}

      {files.length > 0 && (
        <div className="space-y-1 rounded-md border border-border bg-muted px-2.5 py-1.5 text-xs">
          <div className="flex items-center justify-between gap-2">
            <span className="min-w-0 truncate font-mono text-[11px] text-muted-foreground" title={outputPath}>
              {t('projectImport.outputTarget', { path: outputPath })}
            </span>
            {isNativeHost() && (
              <Button
                type="button"
                variant="link"
                size="xs"
                className="h-auto shrink-0 p-0 text-[11px]"
                disabled={isBusy || browseOutputMutation.isPending}
                onClick={() => browseOutputMutation.mutate(outputPath)}
              >
                {t('projectImport.changeOutput')}
              </Button>
            )}
          </div>
          {autoRenamedFrom && (
            <p className="text-[11px] text-status-amber">
              {t('projectImport.outputPreservedExisting', { existing: autoRenamedFrom })}
            </p>
          )}
          {outputExists && overwriteApprovedPath !== outputPath && (
            <div role="group" aria-label={t('projectImport.outputConflictTitle')} className="space-y-1.5">
              <p className="text-[11px] text-status-amber">
                {t('projectImport.outputConflict', { name: splitOutputPath(outputPath).name })}
              </p>
              <div className="flex flex-wrap gap-1.5">
                <Button type="button" variant="outline" size="xs" disabled={isBusy} onClick={approveOverwrite}>
                  {t('projectImport.overwriteOutput')}
                </Button>
                <Button
                  type="button"
                  variant="outline"
                  size="xs"
                  disabled={isBusy || saveAsNewMutation.isPending}
                  onClick={() => saveAsNewMutation.mutate()}
                >
                  {t('projectImport.saveAsNewOutput')}
                </Button>
                {isNativeHost() && (
                  <Button
                    type="button"
                    variant="outline"
                    size="xs"
                    disabled={isBusy || browseOutputMutation.isPending}
                    onClick={() => browseOutputMutation.mutate(outputPath)}
                  >
                    {t('projectImport.changeFolder')}
                  </Button>
                )}
              </div>
            </div>
          )}
          {outputExists && overwriteApprovedPath === outputPath && (
            <p className="text-[11px] text-status-amber">{t('projectImport.overwriteApproved')}</p>
          )}
          {browseOutputMutation.isError && (
            <OutputPickerErrorAlert
              error={browseOutputMutation.error}
              disabled={isBusy || browseOutputMutation.isPending}
              onRetry={() => browseOutputMutation.mutate(outputPath)}
            />
          )}
        </div>
      )}
    </section>
  );
}
