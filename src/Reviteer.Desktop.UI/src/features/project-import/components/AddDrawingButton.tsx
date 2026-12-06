import { useRef, type ChangeEvent } from 'react';
import { FilePlus2 } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { toast } from 'sonner';
import { toQueuedFiles } from '@/features/project-import/api/cadFileIntake';
import { useBrowseCadMutation } from '@/features/project-import/api/useConversionPipeline';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import { Button } from '@/shared/ui/button';

/** Opens the host file picker (browser file input fallback) and queues the chosen CAD drawings. */
export function useAddDrawing() {
  const { t } = useTranslation();
  const addFiles = useProjectImportStore((s) => s.addFiles);
  const browse = useBrowseCadMutation();
  const inputRef = useRef<HTMLInputElement>(null);

  async function addDrawing() {
    try {
      const hostFiles = await browse.mutateAsync();
      if (hostFiles === null) inputRef.current?.click();
    } catch (error) {
      toast.error(error instanceof Error ? error.message : t('projectImport.unsupportedFormat'));
    }
  }

  function onChange(event: ChangeEvent<HTMLInputElement>) {
    const { valid, rejected } = toQueuedFiles(event.target.files);
    if (valid.length > 0) addFiles(valid);
    if (rejected > 0) toast.warning(t('projectImport.unsupportedFormat'));
    event.target.value = '';
  }

  const fileInput = (
    <input ref={inputRef} type="file" accept=".dwg,.dxf" multiple className="hidden" tabIndex={-1}
      aria-hidden="true" onChange={onChange} />
  );
  return { addDrawing: () => void addDrawing(), pending: browse.isPending, fileInput };
}

export function AddDrawingButton({ size = 'default', variant = 'default' }: {
  size?: 'default' | 'sm' | 'lg';
  variant?: 'default' | 'outline';
}) {
  const { t } = useTranslation();
  const { addDrawing, pending, fileInput } = useAddDrawing();
  return (
    <>
      <Button type="button" size={size} variant={variant} disabled={pending} onClick={addDrawing}>
        <FilePlus2 aria-hidden="true" />
        {t('guided.action.addDrawing')}
      </Button>
      {fileInput}
    </>
  );
}
