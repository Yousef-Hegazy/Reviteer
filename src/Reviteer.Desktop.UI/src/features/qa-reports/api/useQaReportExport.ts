import { useMutation } from '@tanstack/react-query';
import type { ConversionResultPayload } from '@/features/project-import/types';

export type QaExportFormat = 'html' | 'json';

export interface QaExportRequest {
  readonly format: QaExportFormat;
  readonly result: ConversionResultPayload;
  readonly title: string;
  readonly locale: string;
  readonly labels: readonly string[];
  readonly diagnostics: readonly string[];
}

export function useQaReportExport() {
  return useMutation({
    mutationFn: async (request: QaExportRequest) => {
      const worker = new Worker(new URL('@/features/qa-reports/workers/qaExport.worker.ts', import.meta.url), { type: 'module' });
      try {
        const blob = await new Promise<Blob>((resolve, reject) => {
          worker.onmessage = (event: MessageEvent<Blob>) => resolve(event.data);
          worker.onerror = reject;
          worker.onmessageerror = reject;
          worker.postMessage(request);
        });
        const url = URL.createObjectURL(blob);
        const link = document.createElement('a');
        link.href = url;
        link.download = 'reviteer-qa-report.' + request.format;
        document.body.append(link);
        link.click();
        link.remove();
        setTimeout(() => URL.revokeObjectURL(url), 1000);
      } finally {
        worker.terminate();
      }
    },
  });
}
