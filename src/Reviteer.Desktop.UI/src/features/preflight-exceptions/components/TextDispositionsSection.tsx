import { useMemo, useState } from 'react';
import { ChevronDown, ChevronRight, Info, RotateCcw, Type } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import {
  useResetTextDispositionMutation,
  useSetTextDispositionMutation,
} from '@/features/preflight-exceptions/api/useTextDispositions';
import {
  getDominantDisposition,
  isShxOnlyWarning,
  needsTextDecision,
  type TextFilter,
} from '@/features/preflight-exceptions/components/textDispositionHelpers';
import { TextLayerGroup } from '@/features/preflight-exceptions/components/TextLayerGroup';
import { usePreflightStore } from '@/features/preflight-exceptions/store/usePreflightStore';
import type { CadTextDisposition, PreflightTextItem } from '@/features/preflight-exceptions/types';
import { Badge } from '@/shared/ui/badge';
import { Button } from '@/shared/ui/button';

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
              className="border-status-amber-border bg-status-amber-bg text-xs text-status-amber tabular-nums"
            >
              {t('preflight.textLabels.decisionBadge', { count: counts.decision })}
            </Badge>
          )}
          {counts.shx > 0 && (
            <Badge
              variant="secondary"
              data-testid="text-shx-badge"
              className="text-xs text-muted-foreground tabular-nums"
            >
              {t('preflight.textLabels.shxBadge', { count: counts.shx })}
            </Badge>
          )}
          {counts.notes > 0 && (
            <Badge
              variant="outline"
              className="border-status-green-border bg-status-green-bg text-xs text-status-green tabular-nums"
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
                  className="text-xs tabular-nums"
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
                className="gap-1 text-xs"
              >
                <RotateCcw className="size-3" aria-hidden="true" />
                <span>{t('preflight.textLabels.undoBulk', { layer: textBulkUndo.cadLayer })}</span>
              </Button>
            )}
          </div>

          {shxFontGroups.length > 0 && (
            <div
              data-testid="shx-warnings-group"
              className="space-y-1 rounded border border-border bg-muted/60 p-2 text-xs"
            >
              <div className="flex items-center gap-1.5 font-medium text-foreground">
                <Info className="size-3.5 shrink-0 text-muted-foreground" aria-hidden="true" />
                <span>{t('preflight.textLabels.shxGroupHeading', { count: counts.shx })}</span>
              </div>
              <p className="text-xs text-muted-foreground">{t('preflight.textLabels.shxInfoNote')}</p>
              <div className="flex flex-wrap gap-1 pt-0.5">
                {shxFontGroups.map((group) => (
                  <Badge
                    key={group.fontName}
                    variant="outline"
                    title={group.detail ?? undefined}
                    className="font-mono text-xs tabular-nums"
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
                return (
                  <TextLayerGroup
                    key={layer}
                    layer={layer}
                    items={items}
                    isLayerExpanded={expandedLayers[layerKey] ?? autoExpandSmall}
                    selectedBulkDisposition={layerDrafts[layer] ?? getDominantDisposition(items)}
                    page={layerPages[layerKey] ?? 0}
                    isPending={isPending}
                    onToggleExpanded={() =>
                      setExpandedLayers((prev) => ({ ...prev, [layerKey]: !(prev[layerKey] ?? autoExpandSmall) }))
                    }
                    onDraftChange={(next) => setLayerDrafts((prev) => ({ ...prev, [layer]: next }))}
                    onBulkApply={(next) => handleBulkApply(layer, items, next)}
                    onPageChange={(next) => setLayerPages((prev) => ({ ...prev, [layerKey]: next }))}
                    onSelectElement={onSelectElement}
                    onChangeDisposition={(target, next) =>
                      setDispositionMutation.mutate({
                        elementId: target.id,
                        cadLayer: target.cadLayer,
                        applyToLayer: false,
                        disposition: next,
                        levelName: target.levelName,
                      })
                    }
                    onRevert={(target) =>
                      resetDispositionMutation.mutate({
                        elementId: target.id,
                        cadLayer: target.cadLayer,
                        applyToLayer: false,
                      })
                    }
                  />
                );
              })}
            </div>
          )}
        </div>
      )}
    </div>
  );
}
