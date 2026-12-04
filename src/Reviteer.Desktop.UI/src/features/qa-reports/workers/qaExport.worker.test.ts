import { afterEach, expect, it, vi } from 'vitest';
import type { QaExportRequest } from '@/features/qa-reports/api/useQaReportExport';

afterEach(() => vi.unstubAllGlobals());

it('prepares HTML for PDF printing with RTL direction and escaped real model data', async () => {
  const send = vi.fn<(file: Blob) => void>();
  const worker = { postMessage: send, onmessage: null as ((event: MessageEvent<QaExportRequest>) => void) | null };
  vi.stubGlobal('self', worker);
  vi.resetModules();
  await import('@/features/qa-reports/workers/qaExport.worker');

  worker.onmessage?.(new MessageEvent('message', {
    data: {
      format: 'pdf',
      locale: 'ar',
      title: 'مراجعة',
      labels: ['Pass', 'Planned', 'Created', 'Skipped'],
      evidenceLabels: ['Source', 'Category', 'Selected', 'Actual'],
      diagnostics: ['<failed>'],
      result: {
        warnings: [],
        build: { succeeded: true, outputRvtPath: 'C:/Models/site.rvt', outcome: 'Usable', elapsedMs: 0, passes: [], warnings: [], errors: [] },
      },
    } satisfies QaExportRequest,
  }));

  const blob = send.mock.calls[0]?.[0];
  expect(blob?.type).toBe('text/html;charset=utf-8');
  const html = await new Promise<string>((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => resolve(String(reader.result));
    reader.onerror = reject;
    reader.readAsText(blob);
  });
  expect(html).toContain('lang="ar" dir="rtl"');
  expect(html).toContain('site.rvt');
  expect(html).toContain('&lt;failed&gt;');
});
