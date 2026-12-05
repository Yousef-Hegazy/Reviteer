import { QaEvidence } from '@/features/qa-reports/components/QaEvidence';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useOpenInRevitMutation } from '@/features/project-import/api/useConversionPipeline';
import { useReopenLocalBuildQaMutation } from '@/features/project-import/api/useBuildAuthority';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import { useBuildAuthorityStore } from '@/features/project-import/store/useBuildAuthorityStore';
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
  const outputPath = useProjectImportStore((state) => state.outputPath);
  const localBuild = useBuildAuthorityStore((state) => state.status);
  const localBuildAccepted = useBuildAuthorityStore((state) => state.accepted);
  const localQa = useBuildAuthorityStore((state) => state.qa);
  const exportReport = useQaReportExport();
  const openModel = useOpenInRevitMutation();
  const reopenLocalQa = useReopenLocalBuildQaMutation();
  const [tab, setTab] = useState('accounting');
  const [search, setSearch] = useState('');
  const [partialFormat, setPartialFormat] = useState<QaExportFormat | null>(null);
  const build = result?.build;
  const output = build?.outputRvtPath ?? (localBuild?.outputAvailable ? outputPath : undefined);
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
  const tr = (key: string, options?: { defaultValue?: string }) => t('qaReport.' + key, options);

  const columns = ['pass', 'planned', 'created', 'skipped'];
  function exportAs(format: QaExportFormat) {
    if (!result) return;
    exportReport.mutate({
      format,
      result,
      title: tr('title'),
      locale: i18n.resolvedLanguage ?? 'en',
      labels: columns.map((key) => tr(key)),
      evidenceLabels: ['source', 'category', 'selected', 'actual'].map((key) => tr(key)),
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
            {((output && build?.succeeded) || (localBuildAccepted && localBuild?.outputAvailable)) && (
              <Button disabled={openModel.isPending || reopenLocalQa.isPending} onClick={() => {
                if (localBuildAccepted && localBuild?.outputAvailable) reopenLocalQa.mutate();
                else if (output) openModel.mutate(output);
              }}>
                {reopenLocalQa.isPending ? tr('reopening', { defaultValue: 'Reopening and checking…' }) : tr('openModel')}
              </Button>
            )}
          </div>
        </header>
        {exportReport.isError && <Alert variant="destructive"><AlertDescription>{tr('exportFailed')}</AlertDescription></Alert>}
        {(openModel.isError || openModel.data?.opened === false || reopenLocalQa.data?.opened === false) && (
          <Alert variant="destructive"><AlertDescription>
            {reopenLocalQa.data?.message ?? tr('openFailed')}
          </AlertDescription></Alert>
        )}
        {reopenLocalQa.isError && (
          <Alert variant="destructive"><AlertDescription>
            {reopenLocalQa.error instanceof Error ? reopenLocalQa.error.message : tr('openFailed')}
          </AlertDescription></Alert>
        )}
        {localBuild && (
          <Card className="gap-3 p-4">
            <header className="flex flex-wrap items-center justify-between gap-2">
              <h2 className="font-semibold">{tr('localBuild', { defaultValue: 'Build accounting' })}</h2>
              <Badge variant={localQa?.parityStatus.toLowerCase().includes('mismatch') ? 'destructive' : 'outline'}>
                <bdi dir="auto">{localQa?.parityStatus ?? localBuild.outcomeKind}</bdi>
              </Badge>
            </header>
            <dl className="grid grid-cols-3 gap-2 text-sm">
              <div><dt className="text-muted-foreground">{tr('planned', { defaultValue: 'Planned' })}</dt><dd className="tabular-nums">{number.format(localBuild.totalPlanned)}</dd></div>
              <div><dt className="text-muted-foreground">{tr('created', { defaultValue: 'Created' })}</dt><dd className="tabular-nums">{number.format(localBuild.totalCreated)}</dd></div>
              <div><dt className="text-muted-foreground">{tr('skipped', { defaultValue: 'Skipped' })}</dt><dd className="tabular-nums">{number.format(localBuild.totalSkipped)}</dd></div>
            </dl>
            {!localQa ? (
              <p role="status" className="text-sm text-muted-foreground">
                {localBuild.outputAvailable
                  ? tr('reopenPending', { defaultValue: 'Reopened model evidence is not available yet. Open the model to verify saved counts.' })
                  : tr('reopenUnavailable', { defaultValue: 'Reopened model evidence is unavailable for this build.' })}
              </p>
            ) : (
              <div className="space-y-3">
                {localQa.countChecks.length > 0 ? (
                  <div className="overflow-hidden rounded-md border border-border">
                    <Table>
                      <TableHeader><TableRow>
                        <TableHead className="text-start">{tr('category', { defaultValue: 'Category' })}</TableHead>
                        <TableHead className="text-start">{tr('committed', { defaultValue: 'Committed' })}</TableHead>
                        <TableHead className="text-start">{tr('reopened', { defaultValue: 'Reopened' })}</TableHead>
                        <TableHead className="text-start">{tr('delta', { defaultValue: 'Delta' })}</TableHead>
                      </TableRow></TableHeader>
                      <TableBody>{localQa.countChecks.map((check) => (
                        <TableRow key={check.category}>
                          <TableCell><bdi dir="auto">{check.category}</bdi></TableCell>
                          <TableCell className="tabular-nums">{number.format(check.committedCount)}</TableCell>
                          <TableCell className="tabular-nums">{number.format(check.reopenedCount)}</TableCell>
                          <TableCell className="tabular-nums">{number.format(check.delta)}</TableCell>
                        </TableRow>
                      ))}</TableBody>
                    </Table>
                  </div>
                ) : (
                  <p className="text-sm text-muted-foreground">{tr('countChecksUnavailable', { defaultValue: 'Reopened count reconciliation is unavailable.' })}</p>
                )}
                {localQa.reopenedLevels?.length ? (
                  <section className="space-y-1">
                    <h3 className="text-sm font-medium">{tr('reopenedLevels', { defaultValue: 'Reopened levels' })}</h3>
                    <ul className="space-y-1 text-sm">
                      {localQa.reopenedLevels.map((level) => (
                        <li key={`${level.name}:${level.elevationMm}`} className="flex justify-between gap-3">
                          <bdi dir="auto" className="min-w-0 break-words">{level.name}</bdi>
                          <bdi className="shrink-0 tabular-nums">{number.format(level.elevationMm)} mm</bdi>
                        </li>
                      ))}
                    </ul>
                  </section>
                ) : (
                  <p className="text-sm text-muted-foreground">{tr('levelsUnavailable', { defaultValue: 'Reopened level names and elevations are unavailable.' })}</p>
                )}
                {localQa.discrepancies.length > 0 && (
                  <Alert variant="destructive"><AlertDescription>
                    <ul className="space-y-1">{localQa.discrepancies.map((item) => <li key={item}><bdi dir="auto">{item}</bdi></li>)}</ul>
                  </AlertDescription></Alert>
                )}
              </div>
            )}
          </Card>
        )}
        {!build && !localBuild ? (
          <Alert>
            <AlertTitle>{tr('emptyTitle')}</AlertTitle>
            <AlertDescription>{tr('emptyDescription')}</AlertDescription>
          </Alert>
        ) : build ? (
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
        ) : null}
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
