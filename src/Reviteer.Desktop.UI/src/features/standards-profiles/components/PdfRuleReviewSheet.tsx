import { useState } from 'react';
import { useMutation } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { toast } from 'sonner';
import {
  useConfirmPdfRulesMutation,
  useRescanPdfRulesMutation,
} from '@/features/standards-profiles/api/useStandardsQueries';
import { useStandardsStore } from '@/features/standards-profiles/store/useStandardsStore';
import type { ExtractedPdfRule } from '@/features/standards-profiles/types';
import { getLocaleDirection, useShellStore } from '@/shared/stores/useShellStore';
import { Button } from '@/shared/ui/button';
import { Checkbox } from '@/shared/ui/checkbox';
import { cn } from '@/shared/ui/cn';
import { photinoBridge } from '@/shared/bridge/photinoBridge';
import { Dialog, DialogClose, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle, DialogTrigger } from '@/shared/ui/dialog';
import { Input } from '@/shared/ui/input';
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from '@/shared/ui/select';
import {
  Sheet,
  SheetContent,
  SheetDescription,
  SheetFooter,
  SheetHeader,
  SheetTitle,
} from '@/shared/ui/sheet';
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from '@/shared/ui/table';

const LAYER_TARGET_OPTIONS = [
  { value: 'wallsExterior', labelKey: 'standards.elements.wallsExterior' },
  { value: 'wallsInterior', labelKey: 'standards.elements.wallsInterior' },
  { value: 'parapets', labelKey: 'standards.elements.parapets' },
  { value: 'doors', labelKey: 'standards.elements.doors' },
  { value: 'windows', labelKey: 'standards.elements.windows' },
] as const;

function ConfidenceDot({ rule }: { rule: ExtractedPdfRule }) {
  const { t } = useTranslation();

  const dotClass =
    rule.confidenceLevel === 'high'
      ? 'bg-status-green'
      : rule.confidenceLevel === 'review'
        ? 'bg-status-amber'
        : 'bg-status-red';

  const suffix =
    rule.confidenceLevel === 'review'
      ? t('standards.pdfSheet.confidenceReview')
      : rule.confidenceLevel === 'low'
        ? t('standards.pdfSheet.confidenceCheck')
        : '';

  return (
    <div className="inline-flex items-center justify-end gap-1.5 font-mono text-[11px] tabular-nums text-foreground">
      <span className={cn('h-2 w-2 shrink-0 rounded-full', dotClass)} aria-hidden="true" />
      <span>
        {rule.confidencePercent}%{suffix ? ` ${suffix}` : ''}
      </span>
    </div>
  );
}

export function PdfRuleReviewSheet() {
  const { t } = useTranslation();
  const locale = useShellStore((s) => s.locale);
  const dir = getLocaleDirection(locale);
  const sheetSide = dir === 'rtl' ? 'left' : 'right';

  const isOpen = useStandardsStore((s) => s.isPdfDrawerOpen);
  const closeDrawer = useStandardsStore((s) => s.closePdfDrawer);
  const selectedProfileId = useStandardsStore((s) => s.selectedProfileId);
  const pdfFileName = useStandardsStore((s) => s.pdfFileName);
  const pdfFilePath = useStandardsStore((s) => s.pdfFilePath);
  const usedCloudOcr = useStandardsStore((s) => s.usedCloudOcr);
  const cloudAvailable = useStandardsStore((s) => s.cloudOcrAvailable);
  const cloudChecksRemaining = useStandardsStore((s) => s.cloudChecksRemaining);
  const extractedRules = useStandardsStore((s) => s.extractedRules);
  const toggleRuleSelected = useStandardsStore((s) => s.toggleRuleSelected);
  const toggleAllRulesSelected = useStandardsStore((s) => s.toggleAllRulesSelected);
  const updateRuleTarget = useStandardsStore((s) => s.updateRuleTarget);
  const applyRescanResult = useStandardsStore((s) => s.applyRescanResult);

  const [cloudPages, setCloudPages] = useState<number[]>([]);
  const pages = [...new Set(extractedRules.map((rule) => rule.pageNumber))];
  const aiCheck = useMutation({
    mutationFn: async () => ({ filePath: pdfFilePath, result: await photinoBridge.invoke<{ findings: { id: string; status: 'supported' | 'uncertain' | 'conflict' }[] }>(
      'standards.crossCheckRules',
      { filePath: pdfFilePath, ruleIds: extractedRules.filter((rule) => rule.selected).map((rule) => rule.id), excerptConsent: true },
      120_000,
    ) }),
  });
  const rescanMutation = useRescanPdfRulesMutation();
  const confirmMutation = useConfirmPdfRulesMutation();

  const reviewCount = extractedRules.filter(
    (r) => r.confidenceLevel !== 'high',
  ).length;
  const selectedCount = extractedRules.filter((r) => r.selected).length;
  const allSelected =
    extractedRules.length > 0 && selectedCount === extractedRules.length;
  const someSelected = selectedCount > 0 && !allSelected;

  const handleRescan = async () => {
    try {
      const result = await rescanMutation.mutateAsync({
        filePath: pdfFilePath,
        pageNumbers: cloudPages,
      });
      aiCheck.reset();
      setCloudPages([]);
      applyRescanResult(result);
      toast.success(t('standards.toasts.cloudRescanDone'));
    } catch (error) {
      toast.error(
        error instanceof Error ? error.message : t('standards.toasts.rescanFailed'),
      );
    }
  };

  const handleConfirmSave = async () => {
    try {
      await confirmMutation.mutateAsync({
        profileId: selectedProfileId,
        fileName: pdfFileName,
        rules: extractedRules,
      });
      closeDrawer();
      toast.success(
        t('standards.toasts.rulesSaved', { count: selectedCount }),
      );
    } catch (error) {
      toast.error(
        error instanceof Error ? error.message : t('standards.toasts.saveFailed'),
      );
    }
  };

  return (
    <Sheet open={isOpen} onOpenChange={(open) => !open && closeDrawer()}>
      <SheetContent
        side={sheetSide}
        className="flex w-full flex-col gap-0 p-0 sm:max-w-[680px] text-start"
      >
        <SheetHeader className="px-6 pt-6 pb-4">
          <SheetTitle className="text-[22px] font-semibold">
            {t('standards.pdfSheet.title')}
          </SheetTitle>
          <SheetDescription className="text-xs">
            {t('standards.pdfSheet.subtitle', {
              fileName: pdfFileName,
              total: extractedRules.length,
              reviewCount,
            })}
          </SheetDescription>
        </SheetHeader>

        <div className="px-6 pb-4">
          <div className="flex items-center justify-between rounded-sm border border-border bg-muted px-4 py-2 text-xs text-muted-foreground">
            <div className="flex items-center gap-2">
              <span
                className={cn(
                  'h-2 w-2 shrink-0 rounded-full',
                  reviewCount > 0 ? 'bg-status-amber' : 'bg-status-green',
                )}
                aria-hidden="true"
              />
              <span>
                {usedCloudOcr
                  ? t('standards.pdfSheet.statusCloudComplete')
                  : t('standards.pdfSheet.statusLocalComplete', {
                      count: reviewCount,
                    })}
              </span>
            </div>
            <span className="font-mono text-[11px]">
              {usedCloudOcr
                ? t('standards.pdfSheet.modeCloud')
                : t('standards.pdfSheet.modeOffline')}
            </span>
          </div>
        </div>

        <div className="flex flex-wrap gap-2 px-6 pb-4">
          <Dialog>
            <DialogTrigger asChild>
              <Button type="button" variant="outline" size="sm" disabled={selectedCount === 0 || selectedCount > 20 || aiCheck.isPending}>
                {t('standards.pdfSheet.checkAi')}
              </Button>
            </DialogTrigger>
            <DialogContent>
              <DialogHeader>
                <DialogTitle>{t('standards.pdfSheet.checkAi')}</DialogTitle>
                <DialogDescription>{t('standards.pdfSheet.aiConsent')}</DialogDescription>
              </DialogHeader>
              <DialogFooter>
                <DialogClose asChild><Button type="button" variant="outline">{t('standards.actions.cancel')}</Button></DialogClose>
                <DialogClose asChild><Button type="button" onClick={() => aiCheck.mutate()}>{t('standards.pdfSheet.checkAi')}</Button></DialogClose>
              </DialogFooter>
            </DialogContent>
          </Dialog>
          {reviewCount > 0 && cloudAvailable && (
            <Dialog>
              <DialogTrigger asChild>
                <Button type="button" variant="outline" size="sm" disabled={cloudChecksRemaining === 0 || rescanMutation.isPending}
                  onClick={() => setCloudPages([])}>{t('standards.pdfSheet.rescanLowConfidence')}</Button>
              </DialogTrigger>
              <DialogContent>
                <DialogHeader>
                  <DialogTitle>{t('standards.pdfSheet.rescanLowConfidence')}</DialogTitle>
                  <DialogDescription>{t('standards.pdfSheet.cloudConsent')}</DialogDescription>
                </DialogHeader>
                <div className="max-h-48 space-y-2 overflow-y-auto">
                  {pages.map((page) => (
                    <label key={page} className="flex items-center gap-2">
                      <Checkbox checked={cloudPages.includes(page)} onCheckedChange={(checked) =>
                        setCloudPages((current) => checked ? [...current, page] : current.filter((value) => value !== page))} />
                      {t('standards.pdfSheet.cloudPage', { page })}
                    </label>
                  ))}
                </div>
                <DialogFooter>
                  <DialogClose asChild><Button type="button" variant="outline">{t('standards.actions.cancel')}</Button></DialogClose>
                  <DialogClose asChild><Button type="button" disabled={cloudPages.length === 0 || cloudPages.length > 20}
                    onClick={() => void handleRescan()}>{t('standards.pdfSheet.rescanLowConfidence')}</Button></DialogClose>
                </DialogFooter>
              </DialogContent>
            </Dialog>
          )}
        </div>
        {reviewCount > 0 && !cloudAvailable && <p className="px-6 pb-4 text-xs text-muted-foreground">{t('standards.pdfSheet.cloudUnavailable')}</p>}
        {aiCheck.isError && <p role="alert" className="px-6 pb-4 text-sm text-status-red">{t('standards.pdfSheet.aiFailed')}</p>}
        <div className="min-h-0 flex-1 overflow-y-auto px-6 pb-6">
          <div className="border-y border-border">
            <Table>
              <TableHeader>
                <TableRow>
                  <TableHead className="w-8">
                    <Checkbox
                      aria-label={t('standards.pdfSheet.selectAll')}
                      checked={
                        allSelected ? true : someSelected ? 'indeterminate' : false
                      }
                      onCheckedChange={(checked) =>
                        toggleAllRulesSelected(checked === true)
                      }
                    />
                  </TableHead>
                  <TableHead>{t('standards.pdfSheet.colRuleFound')}</TableHead>
                  <TableHead className="w-[210px]">
                    {t('standards.pdfSheet.colMapsTo')}
                  </TableHead>
                  <TableHead className="w-[100px] text-end">
                    {t('standards.pdfSheet.colConfidence')}
                  </TableHead>
                </TableRow>
              </TableHeader>
              <TableBody>
                {extractedRules.map((rule) => {
                  const finding = aiCheck.data?.filePath === pdfFilePath
                    ? aiCheck.data.result.findings.find((item) => item.id === rule.id) : undefined;
                  return (
                  <TableRow key={rule.id}>
                    <TableCell>
                      <Checkbox
                        aria-label={t('standards.pdfSheet.selectRule', {
                          rule: rule.extractedText,
                        })}
                        checked={rule.selected}
                        onCheckedChange={() => toggleRuleSelected(rule.id)}
                      />
                    </TableCell>
                    <TableCell className="text-[13px] text-foreground">
                      <span>{t('standards.pdfSheet.cloudPage', { page: rule.pageNumber })}</span>
                      <p><bdi>{rule.extractedText}</bdi></p>
                      {finding && <p className={finding.status === 'supported' ? 'text-status-green' : 'text-status-amber'}>
                        {t(`standards.pdfSheet.${finding.status}`)}
                      </p>}
                    </TableCell>
                    <TableCell>
                      {rule.targetKind === 'layer' ? (
                        <Select
                          value={rule.targetField}
                          onValueChange={(val) =>
                            updateRuleTarget(rule.id, val, rule.targetValue)
                          }
                        >
                          <SelectTrigger className="h-8 text-[13px]">
                            <SelectValue />
                          </SelectTrigger>
                          <SelectContent>
                            {LAYER_TARGET_OPTIONS.map((opt) => (
                              <SelectItem key={opt.value} value={opt.value}>
                                {t(opt.labelKey)}
                              </SelectItem>
                            ))}
                          </SelectContent>
                        </Select>
                      ) : (
                        <Input
                          aria-label={rule.extractedText}
                          className="h-8 font-mono text-[13px] tabular-nums"
                          value={rule.targetValue}
                          onChange={(e) =>
                            updateRuleTarget(
                              rule.id,
                              rule.targetField,
                              e.target.value,
                            )
                          }
                        />
                      )}
                    </TableCell>
                    <TableCell className="text-end">
                      <ConfidenceDot rule={rule} />
                    </TableCell>
                  </TableRow>
                ); })}
              </TableBody>
            </Table>
          </div>
        </div>

        <SheetFooter className="flex-row items-center justify-between border-t border-border px-6 py-4 sm:justify-between">
          {cloudChecksRemaining !== null && <span className="text-xs text-muted-foreground tabular-nums">
            {t('standards.pdfSheet.cloudQuota', { count: cloudChecksRemaining })}
          </span>}
          <div className="flex items-center gap-2">
            <Button type="button" variant="ghost" size="sm" onClick={closeDrawer}>
              {t('standards.actions.cancel')}
            </Button>
            <Button
              type="button"
              size="sm"
              disabled={selectedCount === 0 || confirmMutation.isPending || aiCheck.isPending || rescanMutation.isPending}
              onClick={handleConfirmSave}
            >
              {t('standards.pdfSheet.saveToProfile')}
            </Button>
          </div>
        </SheetFooter>
      </SheetContent>
    </Sheet>
  );
}
