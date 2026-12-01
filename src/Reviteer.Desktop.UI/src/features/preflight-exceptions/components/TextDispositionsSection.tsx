import { useMemo, useState } from 'react';
import { ChevronDown, ChevronRight, RotateCcw, Type } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import {
  useResetTextDispositionMutation,
  useSetTextDispositionMutation,
} from '@/features/preflight-exceptions/api/useTextDispositions';
import type { CadTextDisposition, PreflightTextItem } from '@/features/preflight-exceptions/types';
import { Badge } from '@/shared/ui/badge';
import { Button } from '@/shared/ui/button';
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from '@/shared/ui/select';

type TextFilter = 'all' | 'review' | 'ExportTextNote' | 'RoomLabel' | 'Ignore';

const DISPOSITIONS: readonly CadTextDisposition[] = [
  'ReferenceOnly',
  'ExportTextNote',
  'RoomLabel',
  'Ignore',
];

const PAGE_SIZE = 25;

interface TextDispositionsSectionProps {
  textItems: readonly PreflightTextItem[];
  searchQuery: string;
  disabled: boolean;
  onSelectElement: (elementId: string) => void;
}

export function TextDispositionsSection({
  textItems,
  searchQuery,
  disabled,
  onSelectElement,
}: TextDispositionsSectionProps) {
  const { t } = useTranslation();
  const [expanded, setExpanded] = useState(false);
  const [filter, setFilter] = useState<TextFilter>('all');
  const [page, setPage] = useState(0);
  const setDispositionMutation = useSetTextDispositionMutation();
  const resetDispositionMutation = useResetTextDispositionMutation();

  const isPending = disabled || setDispositionMutation.isPending || resetDispositionMutation.isPending;

  const counts = useMemo(() => {
    let review = 0;
    let notes = 0;
    let rooms = 0;
    let ignored = 0;
    for (const item of textItems) {
      if (item.disposition !== 'Ignore' && (item.reviewFlag || item.diagnosticCode)) review += 1;
      if (item.disposition === 'ExportTextNote') notes += 1;
      if (item.disposition === 'RoomLabel') rooms += 1;
      if (item.disposition === 'Ignore') ignored += 1;
    }
    return { all: textItems.length, review, notes, rooms, ignored };
  }, [textItems]);

  const filtered = useMemo(() => {
    const q = searchQuery.trim().toLowerCase();
    return textItems.filter((item) => {
      if (filter === 'review' && !(item.disposition !== 'Ignore' && (item.reviewFlag || item.diagnosticCode))) {
        return false;
      }
      if (
        (filter === 'ExportTextNote' || filter === 'RoomLabel' || filter === 'Ignore') &&
        item.disposition !== filter
      ) {
        return false;
      }
      if (!q) return true;
      return (
        item.text.toLowerCase().includes(q) ||
        item.originalText.toLowerCase().includes(q) ||
        item.cadLayer.toLowerCase().includes(q) ||
        item.id.toLowerCase().includes(q) ||
        item.sourceEntityId.toLowerCase().includes(q) ||
        (item.tagName?.toLowerCase().includes(q) ?? false) ||
        (item.fontName?.toLowerCase().includes(q) ?? false)
      );
    });
  }, [textItems, filter, searchQuery]);

  if (textItems.length === 0) {
    return null;
  }

  const pageCount = Math.max(1, Math.ceil(filtered.length / PAGE_SIZE));
  const currentPage = Math.min(page, pageCount - 1);
  const visible = filtered.slice(currentPage * PAGE_SIZE, (currentPage + 1) * PAGE_SIZE);

  return (
    <div
      data-testid="text-dispositions-section"
      className="min-w-0 space-y-2 rounded-md border bg-card p-2.5 text-xs"
    >
      <div className="flex items-center justify-between gap-2">
        <Button
          type="button"
          variant="ghost"
          size="xs"
          aria-expanded={expanded}
          onClick={() => setExpanded((prev) => !prev)}
          className="min-w-0 gap-1.5 px-1 font-medium"
        >
          {expanded ? (
            <ChevronDown className="size-3.5 shrink-0" aria-hidden="true" />
          ) : (
            <ChevronRight className="size-3.5 shrink-0 rtl:rotate-180" aria-hidden="true" />
          )}
          <Type className="size-3.5 shrink-0 text-primary" aria-hidden="true" />
          <span className="truncate">{t('preflight.textLabels.heading', { count: counts.all })}</span>
        </Button>

        <div className="flex shrink-0 items-center gap-1">
          {counts.review > 0 && (
            <Badge
              variant="outline"
              className="border-status-amber-border bg-status-amber-bg text-[10px] text-status-amber tabular-nums"
            >
              {t('preflight.textLabels.reviewBadge', { count: counts.review })}
            </Badge>
          )}
          {counts.notes > 0 && (
            <Badge
              variant="outline"
              className="border-status-green-border bg-status-green-bg text-[10px] text-status-green tabular-nums"
            >
              {t('preflight.textLabels.filterNotes', { count: counts.notes })}
            </Badge>
          )}
        </div>
      </div>

      {expanded && (
        <div className="space-y-2 border-t pt-2">
          <div className="flex flex-wrap items-center gap-1">
            {(
              [
                { key: 'all', label: t('preflight.textLabels.filterAll', { count: counts.all }) },
                { key: 'review', label: t('preflight.textLabels.filterReview', { count: counts.review }) },
                { key: 'ExportTextNote', label: t('preflight.textLabels.filterNotes', { count: counts.notes }) },
                { key: 'RoomLabel', label: t('preflight.textLabels.filterRooms', { count: counts.rooms }) },
                { key: 'Ignore', label: t('preflight.textLabels.filterIgnored', { count: counts.ignored }) },
              ] as const
            ).map((opt) => (
              <Button
                key={opt.key}
                type="button"
                size="xs"
                variant={filter === opt.key ? 'default' : 'secondary'}
                aria-pressed={filter === opt.key}
                onClick={() => {
                  setFilter(opt.key);
                  setPage(0);
                }}
                className="text-[11px] tabular-nums"
              >
                {opt.label}
              </Button>
            ))}
          </div>

          {visible.length === 0 ? (
            <p className="py-3 text-center text-muted-foreground">
              {t('preflight.textLabels.noMatching')}
            </p>
          ) : (
            <div className="space-y-2">
              {visible.map((item) => {
                const showOriginal = item.originalText && item.originalText !== item.text;
                const flagCode = item.reviewFlag ?? item.diagnosticCode;
                const flagLabel = flagCode ? t(`preflight.textLabels.flags.${flagCode}`, { defaultValue: flagCode }) : null;
                return (
                  <div
                    key={item.id}
                    data-testid={`text-item-${item.id}`}
                    className="space-y-1.5 rounded border bg-muted/40 p-2"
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
                          <span dir="auto" className="block truncate font-mono text-[10px] text-muted-foreground">
                            {t('preflight.textLabels.originalPrefix')}: {item.originalText}
                          </span>
                        )}
                      </button>
                      <div className="flex shrink-0 items-center gap-1">
                        <Badge variant="secondary" className="font-mono text-[10px]">
                          {item.sourceKind}
                          {item.tagName ? `:${item.tagName}` : ''}
                        </Badge>
                        <Badge variant="outline" className="font-mono text-[10px]">
                          {item.cadLayer}
                        </Badge>
                      </div>
                    </div>

                    <div className="flex flex-wrap items-center gap-1.5 text-[10px] text-muted-foreground tabular-nums">
                      <span dir="ltr">
                        {Math.round(item.rotationDeg)}° · {Math.round(item.heightMm)} mm · {item.horizontalAlignment}/{item.verticalAlignment}
                      </span>
                      {item.fontName && <span className="font-mono">· {item.fontName}</span>}
                    </div>

                    {(flagLabel || item.matchedRoomId) && (
                      <div className="flex flex-wrap items-center gap-1">
                        {flagLabel && (
                          <Badge
                            variant="outline"
                            title={item.reviewDetail ?? item.diagnosticDetail ?? undefined}
                            className="border-status-amber-border bg-status-amber-bg text-[10px] text-status-amber"
                          >
                            {flagLabel}
                          </Badge>
                        )}
                        {item.matchedRoomId && (
                          <Badge
                            variant="outline"
                            className="border-status-green-border bg-status-green-bg text-[10px] text-status-green"
                          >
                            {t('preflight.textLabels.matchedRoom', {
                              name: [item.matchedRoomName, item.matchedRoomNumber].filter(Boolean).join(' #') || item.matchedRoomId,
                            })}
                          </Badge>
                        )}
                      </div>
                    )}

                    {(item.reviewDetail || item.diagnosticDetail) && (
                      <p className="text-[10px] text-muted-foreground">
                        {item.reviewDetail ?? item.diagnosticDetail}
                      </p>
                    )}

                    <div className="flex flex-wrap items-center gap-1.5 pt-0.5">
                      <Select
                        value={item.disposition}
                        disabled={isPending}
                        onValueChange={(next) => {
                          setDispositionMutation.mutate({
                            elementId: item.id,
                            cadLayer: item.cadLayer,
                            applyToLayer: false,
                            disposition: next as CadTextDisposition,
                            levelName: item.levelName,
                          });
                        }}
                      >
                        <SelectTrigger
                          size="sm"
                          aria-label={`${t('preflight.textLabels.dispositionLabel')} ${item.id}`}
                          className="h-7 min-w-[165px] flex-1 bg-card text-[11px]"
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
                        onClick={() =>
                          setDispositionMutation.mutate({
                            elementId: item.id,
                            cadLayer: item.cadLayer,
                            applyToLayer: true,
                            disposition: item.disposition,
                            levelName: item.levelName,
                          })
                        }
                        className="h-7 text-[11px]"
                      >
                        {t('preflight.textLabels.applyToLayer')}
                      </Button>

                      {item.hasEntityOverride && (
                        <Button
                          type="button"
                          size="xs"
                          variant="ghost"
                          disabled={isPending}
                          onClick={() =>
                            resetDispositionMutation.mutate({
                              elementId: item.id,
                              cadLayer: item.cadLayer,
                              applyToLayer: false,
                            })
                          }
                          className="h-7 gap-1 text-[11px]"
                        >
                          <RotateCcw className="size-3" aria-hidden="true" />
                          <span>{t('preflight.textLabels.revert')}</span>
                        </Button>
                      )}
                    </div>
                  </div>
                );
              })}

              {pageCount > 1 && (
                <div className="flex items-center justify-between pt-1">
                  <Button
                    type="button"
                    variant="ghost"
                    size="xs"
                    disabled={currentPage === 0}
                    onClick={() => setPage(currentPage - 1)}
                  >
                    {t('preflight.previous')}
                  </Button>
                  <span className="font-mono text-[10px] text-muted-foreground tabular-nums">
                    {currentPage + 1} / {pageCount}
                  </span>
                  <Button
                    type="button"
                    variant="ghost"
                    size="xs"
                    disabled={currentPage + 1 >= pageCount}
                    onClick={() => setPage(currentPage + 1)}
                  >
                    {t('preflight.next')}
                  </Button>
                </div>
              )}
            </div>
          )}
        </div>
      )}
    </div>
  );
}
