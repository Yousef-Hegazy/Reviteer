import { QaEvidence } from '@/features/qa-reports/components/QaEvidence';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useOpenInRevitMutation } from '@/features/project-import/api/useConversionPipeline';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import { type QaExportFormat, useQaReportExport } from '@/features/qa-reports/api/useQaReportExport';
import { Alert, AlertDescription, AlertTitle } from '@/shared/ui/alert';
import { Badge } from '@/shared/ui/badge';
import { Button } from '@/shared/ui/button';
import { Card } from '@/shared/ui/card';
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from '@/shared/ui/dialog';
import { DropdownMenu, DropdownMenuContent, DropdownMenuItem, DropdownMenuTrigger } from '@/shared/ui/dropdown-menu';
import { Input } from '@/shared/ui/input';
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from '@/shared/ui/table';
import { Tabs, TabsContent, TabsList, TabsTrigger } from '@/shared/ui/tabs';

export function QaReportView() {
  const { t, i18n } = useTranslation();
  const result = useProjectImportStore((state) => state.lastResult);
  const exportReport = useQaReportExport();
  const openModel = useOpenInRevitMutation();
  const [tab, setTab] = useState('accounting');
  const [search, setSearch] = useState('');
  const [partialFormat, setPartialFormat] = useState<QaExportFormat | null>(null);
  const build = result?.build;
  const output = build?.outputRvtPath;
  const name = output?.split(/[\\/]/).pop();
  const warnings = new Set([
    ...(result?.warnings ?? []),
    ...(build?.warnings ?? []),
    ...(build?.passes.flatMap((pass) => pass.warnings) ?? []),
  ]);
  const errors = new Set([
    ...(build?.errors ?? []),
    ...(build?.passes.flatMap((pass) => pass.errors) ?? []),
  ]);
  for (const error of errors) warnings.delete(error);
  const query = search.trim().toLowerCase();
  const matches = (value: string) => value.toLowerCase().includes(query);
  const passes = build?.passes.filter((pass) => matches(pass.passName)) ?? [];
  const arabic = i18n.resolvedLanguage?.startsWith('ar');
  const advisoryMessages = (result?.advisories ?? []).map((advisory) =>
    [advisory.codeReference, arabic ? advisory.titleAr : advisory.title, arabic ? advisory.messageAr : advisory.message].join(' — '));
  const diagnosticMessages = [...new Set([...errors, ...warnings, ...advisoryMessages])];
  const diagnostics = diagnosticMessages.filter(matches);
  const number = new Intl.NumberFormat(i18n.resolvedLanguage);
  const tr = (key: string) => t('qaReport.' + key);

  const columns = ['pass', 'planned', 'created', 'skipped'];
  function exportAs(format: QaExportFormat) {
    if (!result) return;
    exportReport.mutate({
      format,
      result,
      title: tr('title'),
      locale: i18n.resolvedLanguage ?? 'en',
      labels: columns.map(tr),
      evidenceLabels: ['source', 'category', 'selected', 'actual'].map(tr),
      diagnostics: diagnosticMessages,
    });
  }

  function requestExport(format: QaExportFormat) {
    if (build?.outcome === 'Partial') setPartialFormat(format);
    else exportAs(format);
  }

  return (
    <section aria-labelledby="qa-report-title" className="min-h-0 min-w-0 flex-1 overflow-auto bg-background">
      <div className="mx-auto flex max-w-6xl flex-col gap-6 p-6">
        <header className="flex flex-wrap items-start justify-between gap-4">
          <div className="min-w-0">
            <h1 id="qa-report-title" className="text-2xl font-semibold">{tr('title')}</h1>
            {name && <p className="mt-1 break-all text-sm text-muted-foreground"><bdi>{name}</bdi></p>}
          </div>
          <div className="flex flex-wrap gap-2">
            {result && (
              <DropdownMenu>
                <DropdownMenuTrigger asChild>
                  <Button variant="outline" disabled={exportReport.isPending}>{tr('export')}</Button>
                </DropdownMenuTrigger>
                <DropdownMenuContent align="end">
                  <DropdownMenuItem onSelect={() => requestExport('pdf')}>PDF</DropdownMenuItem>
                  <DropdownMenuItem onSelect={() => requestExport('html')}>HTML</DropdownMenuItem>
                  <DropdownMenuItem onSelect={() => requestExport('json')}>JSON</DropdownMenuItem>
                </DropdownMenuContent>
              </DropdownMenu>
            )}
            {output && build?.succeeded && (
              <Button disabled={openModel.isPending} onClick={() => openModel.mutate(output)}>
                {tr('openModel')}
              </Button>
            )}
          </div>
        </header>
        {exportReport.isError && <Alert variant="destructive"><AlertDescription>{tr('exportFailed')}</AlertDescription></Alert>}
        {(openModel.isError || openModel.data?.opened === false) && <Alert variant="destructive"><AlertDescription>{tr('openFailed')}</AlertDescription></Alert>}
        {!build ? (
          <Alert>
            <AlertTitle>{tr('emptyTitle')}</AlertTitle>
            <AlertDescription>{tr('emptyDescription')}</AlertDescription>
          </Alert>
        ) : (
          <Tabs value={tab} onValueChange={(value) => { setTab(value); setSearch(''); }}>
            <Input
              aria-label={tr('filter')}
              className="mb-3 max-w-sm"
              placeholder={tr('filter')}
              value={search}
              onChange={(event) => setSearch(event.target.value)}
            />
            <TabsList className="h-auto flex-wrap justify-start">
              <TabsTrigger value="accounting">{tr('accounting')}</TabsTrigger>
              {(build.elementEvidence || result?.sources?.length) && <TabsTrigger value="evidence">{tr('evidence')}</TabsTrigger>}
              <TabsTrigger value="diagnostics">{tr('diagnostics')}</TabsTrigger>
            </TabsList>
            <TabsContent value="accounting">
              <Card className="gap-0 overflow-hidden py-0">
                <Table>
                  <TableHeader>
                    <TableRow>
                      {columns.map((column) => (
                        <TableHead key={column} scope="col" className="text-start">{tr(column)}</TableHead>
                      ))}
                    </TableRow>
                  </TableHeader>
                  <TableBody>
                    {passes.map((pass) => (
                      <TableRow key={pass.passName}>
                        <TableCell><bdi>{pass.passName}</bdi></TableCell>
                        <TableCell className="tabular-nums">{number.format(pass.plannedCount)}</TableCell>
                        <TableCell className="tabular-nums">{number.format(pass.createdCount)}</TableCell>
                        <TableCell className="tabular-nums">{number.format(pass.skippedCount)}</TableCell>
                      </TableRow>
                    ))}
                  </TableBody>
                </Table>
                {passes.length === 0 && <p className="p-4 text-sm text-muted-foreground">{tr(query ? 'noMatches' : 'noPasses')}</p>}
              </Card>
            </TabsContent>
            {result && <TabsContent value="evidence"><QaEvidence result={result} query={query} /></TabsContent>}
            <TabsContent value="diagnostics">
              {diagnostics.length === 0 ? (
                <p className="py-4 text-sm text-muted-foreground">{tr(query ? 'noMatches' : 'noDiagnostics')}</p>
              ) : (
                <Card className="gap-0 divide-y py-0">
                  {diagnostics.map((message) => (
                    <div key={message} className="flex items-start gap-3 p-4 text-sm">
                      <Badge variant={errors.has(message) ? 'destructive' : 'secondary'}>
                        {tr(errors.has(message) ? 'error' : 'warning')}
                      </Badge>
                      <p className="min-w-0 whitespace-pre-wrap break-words"><bdi>{message}</bdi></p>
                    </div>
                  ))}
                </Card>
              )}
            </TabsContent>
          </Tabs>
        )}
        <Dialog open={partialFormat !== null} onOpenChange={(open) => { if (!open) setPartialFormat(null); }}>
          <DialogContent>
            <DialogHeader>
              <DialogTitle>{tr('partialTitle')}</DialogTitle>
              <DialogDescription>{tr('partialDescription')}</DialogDescription>
            </DialogHeader>
            <DialogFooter>
              <Button variant="outline" onClick={() => setPartialFormat(null)}>{tr('cancel')}</Button>
              <Button onClick={() => {
                if (!partialFormat) return;
                exportAs(partialFormat);
                setPartialFormat(null);
              }}>{tr('confirmPartial')}</Button>
            </DialogFooter>
          </DialogContent>
        </Dialog>
      </div>
    </section>
  );
}
