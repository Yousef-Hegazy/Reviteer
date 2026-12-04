import type { QaExportRequest } from '@/features/qa-reports/api/useQaReportExport';

function escape(value: string) {
  return value.replaceAll('&', '&amp;').replaceAll('<', '&lt;')
    .replaceAll('>', '&gt;').replaceAll('"', '&quot;');
}

self.onmessage = ({ data }: MessageEvent<QaExportRequest>) => {
  const { format, result, title, locale, labels, diagnostics } = data;
  const output = result.build.outputRvtPath?.split(/[\\/]/).pop();
  const passes = result.build.passes.map(({ passName, plannedCount, createdCount, skippedCount }) =>
    [passName, plannedCount, createdCount, skippedCount] as const);
  if (format === 'json') {
    const report = { output, outcome: result.build.outcome, passes: result.build.passes.map((pass) => ({
      name: pass.passName, planned: pass.plannedCount, created: pass.createdCount, skipped: pass.skippedCount,
    })), sources: result.sources, elements: result.build.elementEvidence, diagnostics };
    self.postMessage(new Blob([JSON.stringify(report, null, 2)], { type: 'application/json' }));
    return;
  }

  const number = new Intl.NumberFormat(locale);
  const headers = labels.map((label) => '<th scope="col">' + escape(label) + '</th>').join('');
  const rows = passes.map(([name, ...counts]) => '<tr><th scope="row"><bdi>' + escape(name)
    + '</bdi></th>' + counts.map((count) => '<td>' + number.format(count) + '</td>').join('') + '</tr>').join('');
  const messages = diagnostics.map((message) => '<li><bdi>' + escape(message) + '</bdi></li>').join('');
  const evidence = (result.build.elementEvidence ?? []).map((item) => [
    item.sourceIds.join(', ') || item.modelId,
    item.category,
    item.selectedFamilyOrType,
    [item.actualFamily, item.actualType, item.createdElementId].filter(Boolean).join(' / '),
  ].map((value) => '<td><bdi>' + escape(value ?? '') + '</bdi></td>').join(''));
  const evidenceHeaders = data.evidenceLabels.map((label) => '<th scope="col">' + escape(label) + '</th>').join('');
  const evidenceTable = evidence.length
    ? '<table><thead><tr>' + evidenceHeaders + '</tr></thead><tbody>'
      + evidence.map((row) => '<tr>' + row + '</tr>').join('') + '</tbody></table>'
    : '';
  const html = '<!doctype html><html lang="' + escape(locale) + '" dir="' + (locale.startsWith('ar') ? 'rtl' : 'ltr')
    + '"><meta charset="utf-8"><title>' + escape(title) + '</title><main><h1>' + escape(title) + '</h1>'
    + (output ? '<p><bdi>' + escape(output) + '</bdi></p>' : '')
    + '<table><thead><tr>' + headers + '</tr></thead><tbody>' + rows + '</tbody></table>'
    + evidenceTable
    + (messages ? '<ul>' + messages + '</ul>' : '') + '</main></html>';
  self.postMessage(new Blob([html], { type: 'text/html;charset=utf-8' }));
};
