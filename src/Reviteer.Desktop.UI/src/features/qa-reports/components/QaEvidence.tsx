import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import type { ConversionResultPayload } from '@/features/project-import/types';
import { useViewportStore } from '@/features/viewport-3d/store/useViewportStore';
import { useShellStore } from '@/shared/stores/useShellStore';
import { Button } from '@/shared/ui/button';
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/shared/ui/select';
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from '@/shared/ui/table';

const batchSize = 50;

export function QaEvidence({ result, query }: { result: ConversionResultPayload; query: string }) {
  const { t } = useTranslation();
  const [group, setGroup] = useState('category');
  const [limit, setLimit] = useState(batchSize);
  const tr = (key: string) => t('qaReport.' + key);
  const sources = result.sources ?? [];
  const bySource = new Map(sources.map((source) => [source.id, source]));
  const linked = new Set<string>();
  const output = (result.build.elementEvidence ?? []).map((item) => {
    for (const id of item.sourceIds) linked.add(id);
    const origin = bySource.get(item.sourceIds[0]);
    const actual = [item.actualFamily, item.actualType].filter(Boolean).join(' / ');
    const selected = item.selectedFamilyOrType;
    const status = item.createdElementId == null ? 'Failed'
      : selected && actual && selected !== item.actualFamily && selected !== item.actualType ? 'Substituted'
      : 'Converted';
    return {
      key: item.modelId, id: item.sourceIds.join(', ') || item.modelId, origin, actual,
      selected, status, category: item.category, level: item.levelId, layer: origin?.layer ?? item.sourceLayer,
      verified: item.verifiedInSavedModel, created: item.createdElementId,
    };
  });
  const rows = [...output, ...sources.filter(({ id }) => !linked.has(id)).map((origin) => ({
    key: 'source:' + origin.id, id: origin.id, origin, actual: null, selected: null, status: origin.status,
    category: null, level: null, layer: origin.layer, verified: null, created: null,
  }))];
  const grouping = (row: (typeof rows)[number]) => ({
    category: row.category, level: row.level, layer: row.layer, file: row.origin?.fileName, region: row.origin?.region,
  })[group] ?? '';
  const matches = rows.filter((row) => [row.id, row.actual, row.selected, row.origin?.warning, grouping(row), tr(row.status)]
    .some((value) => value?.toLowerCase().includes(query)));
  matches.sort((a, b) => grouping(a).localeCompare(grouping(b)));

  return (
    <div className="space-y-3">
      <Select value={group} onValueChange={(value) => { setGroup(value); setLimit(batchSize); }}>
        <SelectTrigger aria-label={tr('group')}><SelectValue /></SelectTrigger>
        <SelectContent>
          {['category', 'level', 'layer', 'file', 'region'].map((key) => (
            <SelectItem key={key} value={key}>{tr(key)}</SelectItem>
          ))}
        </SelectContent>
      </Select>
      <Table>
        <TableHeader>
          <TableRow>
            {['source', group, 'status', 'selected', 'actual', 'saved', 'drawing'].map((key) => (
              <TableHead key={key} scope="col" className="text-start">{tr(key)}</TableHead>
            ))}
          </TableRow>
        </TableHeader>
        <TableBody>
          {matches.slice(0, limit).map((row) => (
            <TableRow key={row.key}>
              <TableCell><bdi>{row.id}</bdi></TableCell>
              <TableCell><bdi>{grouping(row)}</bdi></TableCell>
              <TableCell>{tr(row.status)}{row.origin?.warning && <p className="mt-1 max-w-xs whitespace-normal text-muted-foreground"><bdi>{row.origin.warning}</bdi></p>}</TableCell>
              <TableCell><bdi>{row.selected}</bdi></TableCell>
              <TableCell><bdi>{[row.actual, row.created].filter(Boolean).join(' / ')}</bdi></TableCell>
              <TableCell>{row.verified == null ? null : tr(row.verified ? 'verified' : 'missing')}</TableCell>
              <TableCell>
                {row.origin?.location && <Button size="sm" variant="ghost" onClick={() => {
                  if (!row.origin?.location) return;
                  const { x, y } = row.origin.location;
                  const viewport = useViewportStore.getState();
                  viewport.focusRegion({ id: row.origin.id, boundsMm: { minX: x - 500, maxX: x + 500, minY: y - 500, maxY: y + 500 } });
                  viewport.select(row.origin.id);
                  useShellStore.getState().setActiveView('workspace');
                }}>{tr('locate')}</Button>}
              </TableCell>
            </TableRow>
          ))}
        </TableBody>
      </Table>
      {matches.length === 0 && <p className="text-sm text-muted-foreground">{tr('noMatches')}</p>}
      {matches.length > limit && <Button variant="outline" onClick={() => setLimit(limit + batchSize)}>{tr('more')}</Button>}
    </div>
  );
}
