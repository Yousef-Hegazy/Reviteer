import { useMemo, useState } from 'react';
import { ChevronDown, ChevronRight, Info, RotateCcw, Type } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import {
  useResetTextDispositionMutation,
  useSetTextDispositionMutation,
} from '@/features/preflight-exceptions/api/useTextDispositions';
import { usePreflightStore } from '@/features/preflight-exceptions/store/usePreflightStore';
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

const ROW_PAGE_SIZE = 25;

function isShxOnlyWarning(item: PreflightTextItem): boolean {
  if (item.disposition === 'Ignore') return false;
  const code = item.reviewFlag ?? item.diagnosticCode;
  return code === 'UNSUPPORTED_FONT' && (!item.reviewFlag || item.reviewFlag === 'UNSUPPORTED_FONT');
}

function needsTextDecision(item: PreflightTextItem): boolean {
  if (item.disposition === 'Ignore') return false;
  const code = item.reviewFlag ?? item.diagnosticCode;
  if (!code) return false;
  return !isShxOnlyWarning(item);
}

function getDominantDisposition(items: readonly PreflightTextItem[]): CadTextDisposition {
  const counts = new Map<CadTextDisposition, number>();
  for (const item of items) {
    counts.set(item.disposition, (counts.get(item.disposition) ?? 0) + 1);
  }
  let best: CadTextDisposition = items[0]?.disposition ?? 'ReferenceOnly';
  let bestCount = -1;
  for (const [disp, count] of counts.entries()) {
    if (count > bestCount) {
      best = disp;
      bestCount = count;
    }
  }
  return best;
}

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
  const [expandedLayers, setExpandedLayers] = useState<Record<string, boolean>>({});
  const [layerPages, setLayerPages] = useState<Record<string, number>>({});
  const [layerDrafts, setLayerDrafts] = useState<Record<string, CadTextDisposition>>({});

  const textBulkUndo = usePreflightStore((s) => s.textBulkUndo);
  const setTextBulkUndo = usePreflightStore((s) => s.setTextBulkUndo);

  const setDispositionMutation = useSetTextDispositionMutation();
  const resetDispositionMutation = useResetTextDispositionMutation();

  const isPending = disabled || setDispositionMutation.isPending || resetDispositionMutation.isPending;

  const counts = useMemo(() => {
    let decision = 0;
    let shx = 0;
    let notes = 0;
    let rooms = 0;
    let ignored = 0;
    for (const item of textItems) {
      if (needsTextDecision(item)) decision += 1;
      else if (isShxOnlyWarning(item)) shx += 1;
      if (item.disposition === 'ExportTextNote') notes += 1;
      if (item.disposition === 'RoomLabel') rooms += 1;
      if (item.disposition === 'Ignore') ignored += 1;
    }
    return { all: textItems.length, decision, shx, notes, rooms, ignored };
  }, [textItems]);

  const shxFontGroups = useMemo(() => {
    const map = new Map<string, { fontName: string; count: number; detail?: string | null }>();
    for (const item of textItems) {
      if (!isShxOnlyWarning(item)) continue;
      const font = item.fontName?.trim() || 'SHX';
      const existing = map.get(font.toLowerCase());
      if (existing) {
        existing.count += 1;
      } else {
        map.set(font.toLowerCase(), {
          fontName: font,
          count: 1,
          detail: item.diagnosticDetail ?? item.reviewDetail,
        });
      }
    }
    return Array.from(map.values());
  }, [textItems]);

  const filtered = useMemo(() => {
    const q = searchQuery.trim().toLowerCase();
    return textItems.filter((item) => {
      if (filter === 'review' && !needsTextDecision(item)) {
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

  const layerGroups = useMemo(() => {
    const map = new Map<string, { layer: string; items: PreflightTextItem[] }>();
    for (const item of filtered) {
      const key = item.cadLayer.toLowerCase();
      const existing = map.get(key);
      if (existing) {
        existing.items.push(item);
      } else {
        map.set(key, { layer: item.cadLayer, items: [item] });
      }
    }
    return Array.from(map.values());
  }, [filtered]);

  if (textItems.length === 0) {
    return null;
  }

  const autoExpandSmall = (layerGroups.length <= 2 && textItems.length <= 4) || searchQuery.trim().length > 0;

  const handleBulkApply = (layer: string, items: readonly PreflightTextItem[], nextDisp: CadTextDisposition) => {
    if (items.length === 0) return;
    setTextBulkUndo({
      cadLayer: layer,
      appliedDisposition: nextDisp,
      previousItems: items.map((item) => ({
        id: item.id,
        disposition: item.disposition,
        hasEntityOverride: Boolean(item.hasEntityOverride),
        levelName: item.levelName,
      })),
    });
    setDispositionMutation.mutate({
      elementId: items[0].id,
      cadLayer: layer,
      applyToLayer: true,
      disposition: nextDisp,
      levelName: items[0].levelName,
    });
  };

  const handleUndoBulk = async () => {
    if (!textBulkUndo || textBulkUndo.previousItems.length === 0) return;
    const entry = textBulkUndo;
    setTextBulkUndo(null);
    const dominant = getDominantDisposition(
      entry.previousItems.map((p) => ({ disposition: p.disposition }) as PreflightTextItem),
    );
    const first = entry.previousItems[0];
    await setDispositionMutation.mutateAsync({
      elementId: first.id,
      cadLayer: entry.cadLayer,
      applyToLayer: true,
      disposition: dominant,
      levelName: first.levelName,
    });
    const overrides = entry.previousItems.filter((p) => p.disposition !== dominant);
    for (const row of overrides) {
      await setDispositionMutation.mutateAsync({
        elementId: row.id,
        cadLayer: entry.cadLayer,
        applyToLayer: false,
        disposition: row.disposition,
        levelName: row.levelName,
      });
    }
    setLayerDrafts((prev) => ({ ...prev, [entry.cadLayer]: dominant }));
  };

  return (
    <div
      data-testid="text-dispositions-section"
      className="min-w-0 space-y-2 rounded-md border bg-card p-2.5 text-xs"
    >
      <div className="flex flex-wrap items-center justify-between gap-2">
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

        <div className="flex shrink-0 flex-wrap items-center gap-1">
          {counts.decision > 0 && (
            <Badge
              variant="outline"
              data-testid="text-decision-badge"
              className="border-status-amber-border bg-status-amber-bg text-[10px] text-status-amber tabular-nums"
            >
              {t('preflight.textLabels.decisionBadge', { count: counts.decision })}
            </Badge>
          )}
          {counts.shx > 0 && (
            <Badge
              variant="secondary"
              data-testid="text-shx-badge"
              className="text-[10px] text-muted-foreground tabular-nums"
            >
              {t('preflight.textLabels.shxBadge', { count: counts.shx })}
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
          <div className="flex flex-wrap items-center justify-between gap-1.5">
            <div className="flex flex-wrap items-center gap-1">
              {(
                [
                  { key: 'all', label: t('preflight.textLabels.filterAll', { count: counts.all }) },
                  { key: 'review', label: t('preflight.textLabels.filterReview', { count: counts.decision }) },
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
                    setLayerPages({});
                  }}
                  className="text-[11px] tabular-nums"
                >
                  {opt.label}
                </Button>
              ))}
            </div>

            {textBulkUndo && (
              <Button
                type="button"
                size="xs"
                variant="outline"
                data-testid="text-bulk-undo"
                disabled={isPending}
                onClick={() => void handleUndoBulk()}
                className="gap-1 text-[11px]"
              >
                <RotateCcw className="size-3" aria-hidden="true" />
                <span>{t('preflight.textLabels.undoBulk', { layer: textBulkUndo.cadLayer })}</span>
              </Button>
            )}
          </div>

          {shxFontGroups.length > 0 && (
            <div
              data-testid="shx-warnings-group"
              className="space-y-1 rounded border border-border bg-muted/60 p-2 text-[11px]"
            >
              <div className="flex items-center gap-1.5 font-medium text-foreground">
                <Info className="size-3.5 shrink-0 text-muted-foreground" aria-hidden="true" />
                <span>{t('preflight.textLabels.shxGroupHeading', { count: counts.shx })}</span>
              </div>
              <p className="text-[10px] text-muted-foreground">{t('preflight.textLabels.shxInfoNote')}</p>
              <div className="flex flex-wrap gap-1 pt-0.5">
                {shxFontGroups.map((group) => (
                  <Badge
                    key={group.fontName}
                    variant="outline"
                    title={group.detail ?? undefined}
                    className="font-mono text-[10px] tabular-nums"
                  >
                    {t('preflight.textLabels.shxFontCount', {
                      font: group.fontName,
                      count: group.count,
                    })}
                  </Badge>
                ))}
              </div>
            </div>
          )}

          {layerGroups.length === 0 ? (
            <p className="py-3 text-center text-muted-foreground">
              {t('preflight.textLabels.noMatching')}
            </p>
          ) : (
            <div className="space-y-2">
              {layerGroups.map(({ layer, items }) => {
                const layerKey = layer.toLowerCase();
                const isLayerExpanded = expandedLayers[layerKey] ?? autoExpandSmall;
                const dominant = getDominantDisposition(items);
                const selectedBulkDisposition = layerDrafts[layer] ?? dominant;
                const decisionCount = items.filter(needsTextDecision).length;
                const shxCount = items.filter((item) => isShxOnlyWarning(item) && !needsTextDecision(item)).length;
                const page = layerPages[layerKey] ?? 0;
                const pageCount = Math.max(1, Math.ceil(items.length / ROW_PAGE_SIZE));
                const currentPage = Math.min(page, pageCount - 1);
                const visibleRows = items.slice(
                  currentPage * ROW_PAGE_SIZE,
                  (currentPage + 1) * ROW_PAGE_SIZE,
                );

                return (
                  <div
                    key={layer}
                    data-testid={`text-layer-group-${layer}`}
                    className="space-y-1.5 rounded border bg-muted/30 p-2"
                  >
                    <div className="flex flex-wrap items-center justify-between gap-1.5">
                      <div className="flex min-w-0 flex-wrap items-center gap-1.5">
                        <Badge variant="outline" className="font-mono text-[10px]">
                          {layer}
                        </Badge>
                        <span className="text-[11px] font-medium text-foreground tabular-nums">
                          {t('preflight.textLabels.layerCount', { count: items.length })}
                        </span>
                        {decisionCount > 0 && (
                          <Badge
                            variant="outline"
                            className="border-status-amber-border bg-status-amber-bg text-[10px] text-status-amber tabular-nums"
                          >
                            {t('preflight.textLabels.decisionBadge', { count: decisionCount })}
                          </Badge>
                        )}
                        {shxCount > 0 && (
                          <Badge variant="secondary" className="text-[10px] text-muted-foreground tabular-nums">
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
                          setExpandedLayers((prev) => ({
                            ...prev,
                            [layerKey]: !isLayerExpanded,
                          }))
                        }
                        className="h-6 gap-1 px-1.5 text-[11px]"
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
                          setLayerDrafts((prev) => ({
                            ...prev,
                            [layer]: next as CadTextDisposition,
                          }))
                        }
                      >
                        <SelectTrigger
                          size="sm"
                          aria-label={`${t('preflight.textLabels.dispositionLabel')} ${layer}`}
                          className="h-7 min-w-[160px] flex-1 bg-card text-[11px]"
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
                        onClick={() => handleBulkApply(layer, items, selectedBulkDisposition)}
                        className="h-7 text-[11px]"
                      >
                        {t('preflight.textLabels.applyToLayer')}
                      </Button>
                    </div>

                    {isLayerExpanded && (
                      <div className="space-y-1.5 border-t pt-1.5">
                        {visibleRows.map((item) => {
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
                                    <span dir="auto" className="block truncate font-mono text-[10px] text-muted-foreground">
                                      {t('preflight.textLabels.originalPrefix')}: {item.originalText}
                                    </span>
                                  )}
                                </button>
                                <Badge variant="secondary" className="shrink-0 font-mono text-[10px]">
                                  {item.sourceKind}
                                  {item.tagName ? `:${item.tagName}` : ''}
                                </Badge>
                              </div>

                              <div className="flex flex-wrap items-center gap-1.5 text-[10px] text-muted-foreground tabular-nums">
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
                                          ? 'border-status-amber-border bg-status-amber-bg text-[10px] text-status-amber'
                                          : 'text-[10px] text-muted-foreground'
                                      }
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
                                        name:
                                          [item.matchedRoomName, item.matchedRoomNumber].filter(Boolean).join(' #') ||
                                          item.matchedRoomId,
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
                              onClick={() =>
                                setLayerPages((prev) => ({ ...prev, [layerKey]: currentPage - 1 }))
                              }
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
                              onClick={() =>
                                setLayerPages((prev) => ({ ...prev, [layerKey]: currentPage + 1 }))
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
              })}
            </div>
          )}
        </div>
      )}
    </div>
  );
}
