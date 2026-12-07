import { RotateCcw } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import {
  DISPOSITIONS,
  needsTextDecision,
} from '@/features/preflight-exceptions/components/textDispositionHelpers';
import type { CadTextDisposition, PreflightTextItem } from '@/features/preflight-exceptions/types';
import { Badge } from '@/shared/ui/badge';
import { Button } from '@/shared/ui/button';
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/shared/ui/select';

interface TextItemRowProps {
  item: PreflightTextItem;
  isPending: boolean;
  onSelectElement: (elementId: string) => void;
  onChangeDisposition: (item: PreflightTextItem, next: CadTextDisposition) => void;
  onRevert: (item: PreflightTextItem) => void;
}

export function TextItemRow({ item, isPending, onSelectElement, onChangeDisposition, onRevert }: TextItemRowProps) {
  const { t } = useTranslation();
  const showOriginal = item.originalText && item.originalText !== item.text;
  const flagCode = item.reviewFlag ?? item.diagnosticCode;
  const flagLabel = flagCode
    ? t(`preflight.textLabels.flags.${flagCode}`, { defaultValue: flagCode })
    : null;
  const isDecisionFlag = needsTextDecision(item);
  return (
    <div
      key={item.id}
      data-testid={`text-item-${item.id}`}
      className="space-y-1.5 rounded border bg-card p-2"
    >
      <div className="flex items-start justify-between gap-2">
        <button
          type="button"
          onClick={() => onSelectElement(item.sourceEntityId)}
          className="min-w-0 flex-1 text-start hover:underline"
        >
          <span dir="auto" className="block truncate font-medium text-foreground">
            {item.text || '(empty)'}
          </span>
          {showOriginal && (
            <span dir="auto" className="block truncate font-mono text-xs text-muted-foreground">
              {t('preflight.textLabels.originalPrefix')}: {item.originalText}
            </span>
          )}
        </button>
        <Badge variant="secondary" className="shrink-0 font-mono text-xs">
          {item.sourceKind}
          {item.tagName ? `:${item.tagName}` : ''}
        </Badge>
      </div>

      <div className="flex flex-wrap items-center gap-1.5 text-xs text-muted-foreground tabular-nums">
        <span dir="ltr">
          {Math.round(item.rotationDeg)}° · {Math.round(item.heightMm)} mm ·{' '}
          {item.horizontalAlignment}/{item.verticalAlignment}
        </span>
        {item.fontName && <span className="font-mono">· {item.fontName}</span>}
      </div>

      {(flagLabel || item.matchedRoomId) && (
        <div className="flex flex-wrap items-center gap-1">
          {flagLabel && (
            <Badge
              variant={isDecisionFlag ? 'outline' : 'secondary'}
              title={item.reviewDetail ?? item.diagnosticDetail ?? undefined}
              className={
                isDecisionFlag
                  ? 'border-status-amber-border bg-status-amber-bg text-xs text-status-amber'
                  : 'text-xs text-muted-foreground'
              }
            >
              {flagLabel}
            </Badge>
          )}
          {item.matchedRoomId && (
            <Badge
              variant="outline"
              className="border-status-green-border bg-status-green-bg text-xs text-status-green"
            >
              {t('preflight.textLabels.matchedRoom', {
                name:
                  [item.matchedRoomName, item.matchedRoomNumber].filter(Boolean).join(' #') ||
                  item.matchedRoomId,
              })}
            </Badge>
          )}
        </div>
      )}

      {(item.reviewDetail || item.diagnosticDetail) && (
        <p className="text-xs text-muted-foreground">
          {item.reviewDetail ?? item.diagnosticDetail}
        </p>
      )}

      <div className="flex flex-wrap items-center gap-1.5 pt-0.5">
        <Select
          value={item.disposition}
          disabled={isPending}
          onValueChange={(next) => {
            onChangeDisposition(item, next as CadTextDisposition);
          }}
        >
          <SelectTrigger
            size="sm"
            aria-label={`${t('preflight.textLabels.dispositionLabel')} ${item.id}`}
            className="h-7 min-w-[165px] flex-1 bg-card text-xs"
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

        {item.hasEntityOverride && (
          <Button
            type="button"
            size="xs"
            variant="ghost"
            disabled={isPending}
            onClick={() =>
              onRevert(item)
            }
            className="h-7 gap-1 text-xs"
          >
            <RotateCcw className="size-3" aria-hidden="true" />
            <span>{t('preflight.textLabels.revert')}</span>
          </Button>
        )}
      </div>
    </div>
  );
}
