import { useMutation } from '@tanstack/react-query';
import type { ConversionResultPayload } from '@/features/project-import/types';

export type QaExportFormat = 'html' | 'json' | 'pdf';

export interface QaExportRequest {
  readonly format: QaExportFormat;
  readonly result: ConversionResultPayload;
  readonly title: string;
  readonly locale: string;
  readonly labels: readonly string[];
  readonly evidenceLabels: readonly string[];
  readonly diagnostics: readonly string[];
}

async function printReport(blob: Blob, title: string) {
  const frame = document.createElement('iframe');
  frame.className = 'sr-only';
  frame.title = title;
  frame.setAttribute('aria-hidden', 'true');
  frame.tabIndex = -1;
  frame.srcdoc = await blob.text();
  await new Promise<void>((resolve, reject) => {
    frame.onload = () => {
      const reportWindow = frame.contentWindow;
      if (!reportWindow) {
        frame.remove();
        reject(new Error('Could not open print preview.'));
        return;
      }
      reportWindow.addEventListener('afterprint', () => { frame.remove(); resolve(); }, { once: true });
      try {
        reportWindow.print();
      } catch (error) {
        frame.remove();
        reject(error);
      }
    };
    document.body.append(frame);
  });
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
        if (request.format === 'pdf') {
          await printReport(blob, request.title);
          return;
        }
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
