import { ChevronDown, ChevronRight } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import {
  DISPOSITIONS,
  ROW_PAGE_SIZE,
  isShxOnlyWarning,
  needsTextDecision,
} from '@/features/preflight-exceptions/components/textDispositionHelpers';
import { TextItemRow } from '@/features/preflight-exceptions/components/TextItemRow';
import type { CadTextDisposition, PreflightTextItem } from '@/features/preflight-exceptions/types';
import { Badge } from '@/shared/ui/badge';
import { Button } from '@/shared/ui/button';
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/shared/ui/select';

interface TextLayerGroupProps {
  layer: string;
  items: readonly PreflightTextItem[];
  isLayerExpanded: boolean;
  selectedBulkDisposition: CadTextDisposition;
  page: number;
  isPending: boolean;
  onToggleExpanded: () => void;
  onDraftChange: (next: CadTextDisposition) => void;
  onBulkApply: (next: CadTextDisposition) => void;
  onPageChange: (page: number) => void;
  onSelectElement: (elementId: string) => void;
  onChangeDisposition: (item: PreflightTextItem, next: CadTextDisposition) => void;
  onRevert: (item: PreflightTextItem) => void;
}

export function TextLayerGroup({
  layer,
  items,
  isLayerExpanded,
  selectedBulkDisposition,
  page,
  isPending,
  onToggleExpanded,
  onDraftChange,
  onBulkApply,
  onPageChange,
  onSelectElement,
  onChangeDisposition,
  onRevert,
}: TextLayerGroupProps) {
  const { t } = useTranslation();
  const decisionCount = items.filter(needsTextDecision).length;
  const shxCount = items.filter((item) => isShxOnlyWarning(item) && !needsTextDecision(item)).length;
  const pageCount = Math.max(1, Math.ceil(items.length / ROW_PAGE_SIZE));
  const currentPage = Math.min(page, pageCount - 1);
  const visibleRows = items.slice(currentPage * ROW_PAGE_SIZE, (currentPage + 1) * ROW_PAGE_SIZE);

  return (
    <div
      
      data-testid={`text-layer-group-${layer}`}
      className="space-y-1.5 rounded border bg-muted/30 p-2"
    >
      <div className="flex flex-wrap items-center justify-between gap-1.5">
        <div className="flex min-w-0 flex-wrap items-center gap-1.5">
          <Badge variant="outline" className="font-mono text-xs">
            {layer}
          </Badge>
          <span className="text-xs font-medium text-foreground tabular-nums">
            {t('preflight.textLabels.layerCount', { count: items.length })}
          </span>
          {decisionCount > 0 && (
            <Badge
              variant="outline"
              className="border-status-amber-border bg-status-amber-bg text-xs text-status-amber tabular-nums"
            >
              {t('preflight.textLabels.decisionBadge', { count: decisionCount })}
            </Badge>
          )}
          {shxCount > 0 && (
            <Badge variant="secondary" className="text-xs text-muted-foreground tabular-nums">
              {t('preflight.textLabels.shxBadge', { count: shxCount })}
            </Badge>
          )}
        </div>

        <Button
          type="button"
          size="xs"
          variant="ghost"
          aria-expanded={isLayerExpanded}
          onClick={() =>
            onToggleExpanded()
          }
          className="h-6 gap-1 px-1.5 text-xs"
        >
          {isLayerExpanded ? (
            <ChevronDown className="size-3" aria-hidden="true" />
          ) : (
            <ChevronRight className="size-3 rtl:rotate-180" aria-hidden="true" />
          )}
          <span>
            {isLayerExpanded
              ? t('preflight.textLabels.hideRowOverrides')
              : t('preflight.textLabels.showRowOverrides', { count: items.length })}
          </span>
        </Button>
      </div>

      <div className="flex flex-wrap items-center gap-1.5">
        <Select
          value={selectedBulkDisposition}
          disabled={isPending}
          onValueChange={(next) =>
            onDraftChange(next as CadTextDisposition)
          }
        >
          <SelectTrigger
            size="sm"
            aria-label={`${t('preflight.textLabels.dispositionLabel')} ${layer}`}
            className="h-7 min-w-[160px] flex-1 bg-card text-xs"
          >
            <SelectValue />
          </SelectTrigger>
          <SelectContent>
            {DISPOSITIONS.map((disp) => (
              <SelectItem key={disp} value={disp} className="text-xs">
                {t(`preflight.textLabels.dispositions.${disp}`)}
              </SelectItem>
            ))}
          </SelectContent>
        </Select>

        <Button
          type="button"
          size="xs"
          variant="outline"
          disabled={isPending}
          onClick={() => onBulkApply(selectedBulkDisposition)}
          className="h-7 text-xs"
        >
          {t('preflight.textLabels.applyToLayer')}
        </Button>
      </div>

      {isLayerExpanded && (
        <div className="space-y-1.5 border-t pt-1.5">
          {visibleRows.map((item) => (
            <TextItemRow
          key={item.id}
          item={item}
          isPending={isPending}
          onSelectElement={onSelectElement}
          onChangeDisposition={onChangeDisposition}
          onRevert={onRevert}
        />
          ))}

          {pageCount > 1 && (
            <div className="flex items-center justify-between pt-1">
              <Button
                type="button"
                variant="ghost"
                size="xs"
                disabled={currentPage === 0}
                onClick={() =>
                  onPageChange(currentPage - 1)
                }
              >
                {t('preflight.previous')}
              </Button>
              <span className="font-mono text-xs text-muted-foreground tabular-nums">
                {currentPage + 1} / {pageCount}
              </span>
              <Button
                type="button"
                variant="ghost"
                size="xs"
                disabled={currentPage + 1 >= pageCount}
                onClick={() =>
                  onPageChange(currentPage + 1)
                }
              >
                {t('preflight.next')}
              </Button>
            </div>
          )}
        </div>
      )}
    </div>
  );
}
