import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useApplyTier1OverrideMutation } from '@/features/preflight-exceptions/api/usePreflightExceptions';
import type { PreflightExceptionItem } from '@/features/preflight-exceptions/types';
import { Button } from '@/shared/ui/button';
import { Card, CardContent } from '@/shared/ui/card';
import { Input } from '@/shared/ui/input';
import { Label } from '@/shared/ui/label';
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from '@/shared/ui/select';

const REVIT_CATEGORIES = ['Walls', 'Doors', 'Windows', 'Columns', 'Floors', 'Stairs', 'Grids', 'Ignore'] as const;

const FAMILIES_BY_CATEGORY: Record<string, string[]> = {
  Walls: [
    'Basic Wall: Exterior 200mm',
    'Basic Wall: Interior 150mm',
    'Najdi Parapet 235mm',
    'Curtain Wall 150mm',
  ],
  Doors: ['Single-Flush 900x2100', 'Sliding Door 900mm', 'Double-Entrance 1800x2400'],
  Windows: ['Fixed Window 1800x1400', 'Casement 1200x1200', 'Najdi Louvered 900x1200'],
  Columns: ['Concrete-Rectangular-Column 400x400', 'Concrete-Round-Column 350mm'],
  Floors: ['Generic 200mm', 'Wet Area Slab 180mm'],
  Stairs: ['Assembled Stair', 'Monolithic Stair'],
  Grids: ['Grid'],
  Ignore: ['Ignore'],
};

interface Tier1RemapPanelProps {
  item: PreflightExceptionItem | null;
  layerMatchCount: number;
}

export function Tier1RemapPanel({ item, layerMatchCount }: Tier1RemapPanelProps) {
  const { t } = useTranslation();
  const applyMutation = useApplyTier1OverrideMutation();

  const [category, setCategory] = useState(item?.suggestedCategory ?? 'Walls');
  const [family, setFamily] = useState(item?.suggestedFamily ?? 'Basic Wall: Exterior 200mm');
  const [levelName, setLevelName] = useState(item?.levelName ?? 'Level 01 Ground');
  const [heightMm, setHeightMm] = useState(String(item?.defaultHeightMm ?? 3200));
  const [sillMm, setSillMm] = useState(String(item?.defaultSillMm ?? 0));

  useEffect(() => {
    if (!item) return;
    setCategory(REVIT_CATEGORIES.includes(item.suggestedCategory as typeof REVIT_CATEGORIES[number]) ? item.suggestedCategory : 'Walls');
    setFamily(item.suggestedFamily);
    setLevelName(item.levelName);
    setHeightMm(String(item.defaultHeightMm));
    setSillMm(String(item.defaultSillMm));
  }, [item]);

  if (!item) {
    return (
      <Card>
        <CardContent className="p-4 text-xs text-muted-foreground">
          {t('preflight.selectPrompt')}
        </CardContent>
      </Card>
    );
  }

  const familyOptions = FAMILIES_BY_CATEGORY[category] ?? FAMILIES_BY_CATEGORY.Walls;
  const activeFamily = familyOptions.includes(family) ? family : familyOptions[0];

  const submit = (applyToLayer: boolean) => {
    applyMutation.mutate({
      elementId: item.elementId,
      cadLayer: item.cadLayer,
      applyToLayer,
      category,
      family: activeFamily,
      levelName: levelName.trim() || item.levelName,
      heightMm: Number(heightMm) || item.defaultHeightMm,
      sillMm: Number(sillMm) || 0,
    });
  };

  return (
    <Card>
      <CardContent className="flex flex-col gap-3 p-4">
        <div className="flex items-center justify-between gap-2 text-xs">
          <span className="font-medium text-primary">
            {t('preflight.elementLabel', { id: item.elementId, layer: item.cadLayer })}
          </span>
          <span className="font-mono text-muted-foreground tabular-nums">
            {t('preflight.instanceCount', { count: layerMatchCount })}
          </span>
        </div>

        <div className="grid grid-cols-2 gap-2">
          <div className="flex flex-col gap-1">
            <Label htmlFor="tier1-category" className="text-xs text-muted-foreground">
              {t('preflight.tier1.category')}
            </Label>
            <Select
              value={category}
              onValueChange={(nextCategory) => {
                setCategory(nextCategory);
                const nextList = FAMILIES_BY_CATEGORY[nextCategory];
                if (nextList?.length) setFamily(nextList[0]);
              }}
            >
              <SelectTrigger id="tier1-category" size="sm" className="w-full text-xs">
                <SelectValue />
              </SelectTrigger>
              <SelectContent>
                {REVIT_CATEGORIES.map((cat) => (
                  <SelectItem key={cat} value={cat}>
                    {cat}
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
          </div>

          <div className="flex flex-col gap-1">
            <Label htmlFor="tier1-family" className="text-xs text-muted-foreground">
              {t('preflight.tier1.family')}
            </Label>
            <Select value={activeFamily} onValueChange={setFamily}>
              <SelectTrigger id="tier1-family" size="sm" className="w-full text-xs">
                <SelectValue />
              </SelectTrigger>
              <SelectContent>
                {familyOptions.map((fam) => (
                  <SelectItem key={fam} value={fam}>
                    {fam}
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
          </div>
        </div>

        <div className="grid grid-cols-4 gap-2">
          <div className="col-span-2 flex flex-col gap-1">
            <Label htmlFor="tier1-level" className="text-xs text-muted-foreground">
              {t('preflight.tier1.level')}
            </Label>
            <Input
              id="tier1-level"
              value={levelName}
              onChange={(e) => setLevelName(e.target.value)}
              className="h-8 font-mono text-xs"
            />
          </div>
          <div className="flex flex-col gap-1">
            <Label htmlFor="tier1-height" className="text-xs text-muted-foreground">
              {t('preflight.tier1.heightMm')}
            </Label>
            <Input
              id="tier1-height"
              type="number"
              dir="ltr"
              value={heightMm}
              onChange={(e) => setHeightMm(e.target.value)}
              className="h-8 font-mono text-xs tabular-nums"
            />
          </div>
          <div className="flex flex-col gap-1">
            <Label htmlFor="tier1-sill" className="text-xs text-muted-foreground">
              {t('preflight.tier1.sillMm')}
            </Label>
            <Input
              id="tier1-sill"
              type="number"
              dir="ltr"
              value={sillMm}
              onChange={(e) => setSillMm(e.target.value)}
              className="h-8 font-mono text-xs tabular-nums"
            />
          </div>
        </div>

        <div className="flex items-center gap-2 pt-1">
          <Button
            type="button"
            size="sm"
            variant="secondary"
            disabled={applyMutation.isPending}
            onClick={() => submit(false)}
            className="flex-1 text-xs"
          >
            {t('preflight.tier1.applyElement')}
          </Button>
          <Button
            type="button"
            size="sm"
            variant="default"
            disabled={applyMutation.isPending}
            onClick={() => submit(true)}
            className="flex-1 text-xs"
          >
            {t('preflight.tier1.applyLayer', { layer: item.cadLayer, count: layerMatchCount })}
          </Button>
        </div>
      </CardContent>
    </Card>
  );
}
