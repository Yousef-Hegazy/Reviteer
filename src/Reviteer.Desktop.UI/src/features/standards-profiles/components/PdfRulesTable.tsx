import { useTranslation } from 'react-i18next';
import { useStandardsStore } from '@/features/standards-profiles/store/useStandardsStore';
import type { ExtractedPdfRule } from '@/features/standards-profiles/types';
import { Checkbox } from '@/shared/ui/checkbox';
import { cn } from '@/shared/ui/cn';
import { Input } from '@/shared/ui/input';
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/shared/ui/select';
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from '@/shared/ui/table';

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
    <div className="inline-flex items-center justify-end gap-1.5 font-mono text-xs tabular-nums text-foreground">
      <span className={cn('h-2 w-2 shrink-0 rounded-full', dotClass)} aria-hidden="true" />
      <span>
        {rule.confidencePercent}%{suffix ? ` ${suffix}` : ''}
      </span>
    </div>
  );
}

export type AiFindingStatus = 'supported' | 'uncertain' | 'conflict';

interface PdfRulesTableProps {
  rules: readonly ExtractedPdfRule[];
  allSelected: boolean;
  someSelected: boolean;
  findingFor: (ruleId: string) => { status: AiFindingStatus } | undefined;
}

export function PdfRulesTable({ rules, allSelected, someSelected, findingFor }: PdfRulesTableProps) {
  const { t } = useTranslation();
  const toggleRuleSelected = useStandardsStore((s) => s.toggleRuleSelected);
  const toggleAllRulesSelected = useStandardsStore((s) => s.toggleAllRulesSelected);
  const updateRuleTarget = useStandardsStore((s) => s.updateRuleTarget);
  return (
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
            {rules.map((rule) => {
              const finding = findingFor(rule.id);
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
  );
}
