import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { KnownDistanceCheckField } from '@/features/project-import/components/KnownDistanceCheckField';
import { useCoordinationDecision } from '@/features/project-import/api/useConversionPipeline';
import { useProjectImportStore } from '@/features/project-import/store/useProjectImportStore';
import type { QueuedCadFile } from '@/features/project-import/types';
import type { CadFileRole, CadRegionOverride, CadRegionRole, KnownDistanceCheck } from '@/shared/contracts/generated';
import { Badge } from '@/shared/ui/badge';
import { Button } from '@/shared/ui/button';
import { Checkbox } from '@/shared/ui/checkbox';
import { Input } from '@/shared/ui/input';
import { Label } from '@/shared/ui/label';
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from '@/shared/ui/select';
import { Separator } from '@/shared/ui/separator';
import {
  Sheet,
  SheetContent,
  SheetDescription,
  SheetFooter,
  SheetHeader,
  SheetTitle,
} from '@/shared/ui/sheet';

const CAD_ROLES: readonly CadFileRole[] = [
  'PrimaryPlan',
  'Building',
  'FloorPlan',
  'Xref',
  'SiteSurvey',
  'Elevation',
  'Section',
  'Detail',
  'Reference',
];

const REGION_ROLES: readonly CadRegionRole[] = [
  'Building',
  'Storey',
  'SectionElevation',
  'Detail',
  'Reference',
];

const SCALE_PRESETS: ReadonlyArray<{ value: string; labelKey: string; scale?: number }> = [
  { value: 'auto', labelKey: 'projectImport.coordination.scaleAuto' },
  { value: '1', labelKey: 'projectImport.coordination.scaleMm', scale: 1 },
  { value: '10', labelKey: 'projectImport.coordination.scaleCm', scale: 10 },
  { value: '1000', labelKey: 'projectImport.coordination.scaleM', scale: 1000 },
  { value: '25.4', labelKey: 'projectImport.coordination.scaleIn', scale: 25.4 },
  { value: '304.8', labelKey: 'projectImport.coordination.scaleFt', scale: 304.8 },
  { value: 'custom', labelKey: 'projectImport.coordination.scaleCustom' },
];

function resolveScalePresetValue(scale: number | null | undefined): string {
  if (!scale || !Number.isFinite(scale)) return 'auto';
  const match = SCALE_PRESETS.find((p) => p.scale !== undefined && Math.abs(p.scale - scale) < 1e-6);
  return match ? match.value : 'custom';
}

function parseOptionalNumber(raw: string): number | null {
  const trimmed = raw.trim();
  if (!trimmed) return null;
  const parsed = Number(trimmed);
  return Number.isFinite(parsed) ? parsed : null;
}

export function CadFileCoordinationSheet() {
  const { t, i18n } = useTranslation();
  const isRtl = i18n.dir() === 'rtl';
  const files = useProjectImportStore((s) => s.files);
  const editingId = useProjectImportStore((s) => s.editingCoordinationFileId);
  const decision = useCoordinationDecision();
  const setEditingId = useProjectImportStore((s) => s.setEditingCoordinationFileId);
  const setFileCoordination = useProjectImportStore((s) => s.setFileCoordination);

  const file = files.find((f) => f.id === editingId) ?? null;
  const [lastFile, setLastFile] = useState<QueuedCadFile | null>(null);
  const activeFile = file ?? lastFile;
  const summary = activeFile
    ? decision?.files.find((s) => s.path.toLowerCase() === activeFile.path.toLowerCase()) ?? null
    : null;

  const [customScale, setCustomScale] = useState('');
  const [measuredUnits, setMeasuredUnits] = useState('');
  const [knownMm, setKnownMm] = useState('');
  const [txInput, setTxInput] = useState('');
  const [tyInput, setTyInput] = useState('');
  const [elevInput, setElevInput] = useState('');
  const [rotInput, setRotInput] = useState('');
  const [levelInput, setLevelInput] = useState('');

  useEffect(() => {
    if (!file) return;
    setLastFile(file);
    const ov = file.coordinationOverride;
    setCustomScale(ov?.explicitMillimetersPerUnit ? String(ov.explicitMillimetersPerUnit) : '');
    setMeasuredUnits(ov?.knownDistanceCheck ? String(ov.knownDistanceCheck.measuredDrawingUnits) : '');
    setKnownMm(ov?.knownDistanceCheck ? String(ov.knownDistanceCheck.knownDistanceMm) : '');
    setTxInput(ov?.translationXMm !== undefined && ov?.translationXMm !== null ? String(ov.translationXMm) : '');
    setTyInput(ov?.translationYMm !== undefined && ov?.translationYMm !== null ? String(ov.translationYMm) : '');
    setElevInput(ov?.elevationMm !== undefined && ov?.elevationMm !== null ? String(ov.elevationMm) : '');
    setRotInput(ov?.rotationDeg !== undefined && ov?.rotationDeg !== null ? String(ov.rotationDeg) : '');
    setLevelInput(ov?.levelName ?? '');
  }, [file]);

  if (!activeFile) {
    return null;
  }

  const targetFile = activeFile;
  const ov = targetFile.coordinationOverride;
  const activeRole: CadFileRole = ov?.role ?? targetFile.cadRole ?? (targetFile.role === 'xref' ? 'Xref' : 'PrimaryPlan');
  const fileRegions = (decision?.regions ?? []).filter(
    (r) => r.filePath.toLowerCase() === targetFile.path.toLowerCase(),
  );
  const updateRegionOverride = (regionId: string, patch: Partial<CadRegionOverride>) => {
    const existing = ov?.regions ?? [];
    const current = existing.find((r) => r.regionId === regionId) ?? { regionId };
    const nextItem: CadRegionOverride = { ...current, ...patch, regionId };
    const nextRegions = [...existing.filter((r) => r.regionId !== regionId), nextItem];
    setFileCoordination(targetFile.id, { regions: nextRegions });
  };
  const scalePreset = resolveScalePresetValue(ov?.explicitMillimetersPerUnit);
  const activeScale = ov?.explicitMillimetersPerUnit ?? summary?.effectiveMillimetersPerUnit ?? 1;

  const handleScalePresetChange = (value: string) => {
    if (value === 'auto') {
      setCustomScale('');
      setFileCoordination(targetFile.id, { explicitMillimetersPerUnit: null });
      return;
    }
    if (value === 'custom') {
      const parsed = parseOptionalNumber(customScale) ?? summary?.suggestedMillimetersPerUnit ?? activeScale;
      setCustomScale(String(parsed));
      setFileCoordination(targetFile.id, { explicitMillimetersPerUnit: parsed > 0 ? parsed : null });
      return;
    }
    const parsed = Number(value);
    setCustomScale(value);
    setFileCoordination(targetFile.id, { explicitMillimetersPerUnit: parsed });
  };

  const runKnownDistanceCheck = (applyDerivedScale: boolean) => {
    const measured = parseOptionalNumber(measuredUnits);
    const known = parseOptionalNumber(knownMm);
    if (!measured || measured <= 0 || !known || known <= 0) return;
    const implied = known / measured;
    const relErr = activeScale > 0 ? (Math.abs(implied - activeScale) / activeScale) * 100 : 0;
    const check: KnownDistanceCheck = {
      measuredDrawingUnits: measured,
      knownDistanceMm: known,
      impliedMillimetersPerUnit: Number(implied.toFixed(6)),
      relativeErrorPercent: Number(relErr.toFixed(3)),
      passed: applyDerivedScale || relErr <= 2.0,
      applyDerivedScale,
    };
    setFileCoordination(targetFile.id, {
      knownDistanceCheck: check,
      ...(applyDerivedScale ? { explicitMillimetersPerUnit: check.impliedMillimetersPerUnit } : {}),
    });
    if (applyDerivedScale) {
      setCustomScale(String(check.impliedMillimetersPerUnit));
    }
  };

  const commitTransforms = () => {
    const nextLevel = levelInput.trim() || null;
    const nextTx = parseOptionalNumber(txInput);
    const nextTy = parseOptionalNumber(tyInput);
    const nextElev = parseOptionalNumber(elevInput);
    const nextRot = parseOptionalNumber(rotInput);
    if (
      (ov?.levelName ?? null) === nextLevel &&
      (ov?.translationXMm ?? null) === nextTx &&
      (ov?.translationYMm ?? null) === nextTy &&
      (ov?.elevationMm ?? null) === nextElev &&
      (ov?.rotationDeg ?? null) === nextRot
    ) {
      return;
    }
    setFileCoordination(targetFile.id, {
      levelName: nextLevel,
      translationXMm: nextTx,
      translationYMm: nextTy,
      elevationMm: nextElev,
      rotationDeg: nextRot,
    });
  };

  return (
    <Sheet open={Boolean(file)} onOpenChange={(open) => { if (!open) setEditingId(null); }}>
      <SheetContent
        side={isRtl ? 'left' : 'right'}
        className="flex h-full max-h-dvh w-full flex-col gap-0 overflow-hidden p-0 sm:max-w-md"
      >
        <SheetHeader className="shrink-0 border-b border-border">
          <SheetTitle className="truncate">{t('projectImport.coordination.sheetTitle')}</SheetTitle>
          <SheetDescription className="truncate font-mono text-xs">{targetFile.name}</SheetDescription>
        </SheetHeader>

        <div
          data-testid="coordination-sheet-body"
          tabIndex={0}
          role="region"
          aria-label={t('projectImport.coordination.sheetTitle')}
          className="min-h-0 flex-1 overflow-y-auto px-4 py-4 outline-none focus-visible:ring-2 focus-visible:ring-ring focus-visible:ring-inset"
        >
          <div className="space-y-4">
            <div className="space-y-2">
              <Label htmlFor="coord-role-select" className="text-xs font-medium">
                {t('projectImport.coordination.roleLabel')}
              </Label>
              <Select
                value={activeRole}
                onValueChange={(value) => setFileCoordination(targetFile.id, { role: value as CadFileRole })}
              >
                <SelectTrigger id="coord-role-select" className="w-full text-xs">
                  <SelectValue />
                </SelectTrigger>
                <SelectContent>
                  {CAD_ROLES.map((r) => (
                    <SelectItem key={r} value={r} className="text-xs">
                      {t(`projectImport.coordination.roles.${r}`)}
                    </SelectItem>
                  ))}
                </SelectContent>
              </Select>
            </div>

            <Separator />

            <div className="space-y-2">
              <h4 className="text-xs font-semibold text-foreground">
                {t('projectImport.coordination.unitsSection')}
              </h4>
              {summary && (
                <div className="space-y-1 rounded-md border border-border bg-muted p-2 text-xs">
                  <p className="font-mono text-muted-foreground">
                    {t('projectImport.coordination.detectedUnits', {
                      label: summary.detectedUnitLabel,
                      code: summary.detectedInsUnits,
                    })}
                  </p>
                  <p className="font-mono text-foreground tabular-nums">
                    {t('projectImport.coordination.effectiveScale', {
                      scale: summary.effectiveMillimetersPerUnit,
                    })}
                  </p>
                </div>
              )}

              <div className="space-y-1.5">
                <Label htmlFor="coord-scale-select" className="text-xs">
                  {t('projectImport.coordination.scalePresetLabel')}
                </Label>
                <Select value={scalePreset} onValueChange={handleScalePresetChange}>
                  <SelectTrigger id="coord-scale-select" className="w-full text-xs">
                    <SelectValue />
                  </SelectTrigger>
                  <SelectContent>
                    {SCALE_PRESETS.map((p) => (
                      <SelectItem key={p.value} value={p.value} className="text-xs">
                        {t(p.labelKey)}
                      </SelectItem>
                    ))}
                  </SelectContent>
                </Select>
              </div>

              {scalePreset === 'custom' && (
                <div className="flex items-center gap-2">
                  <Input
                    type="number"
                    step="any"
                    min="0.000001"
                    value={customScale}
                    onChange={(e) => setCustomScale(e.target.value)}
                    placeholder={t('projectImport.coordination.customScalePlaceholder')}
                    aria-label={t('projectImport.coordination.scaleCustom')}
                    className="font-mono text-xs tabular-nums"
                  />
                  <Button
                    type="button"
                    size="xs"
                    variant="outline"
                    onClick={() => {
                      const val = parseOptionalNumber(customScale);
                      if (val && val > 0) {
                        setFileCoordination(targetFile.id, { explicitMillimetersPerUnit: val });
                      }
                    }}
                  >
                    {t('projectImport.coordination.applyAndClose')}
                  </Button>
                </div>
              )}

              {summary?.unitStatus === 'ContradictoryUnits' && (
                <label className="flex items-center gap-2 text-xs text-status-amber">
                  <Checkbox
                    checked={Boolean(ov?.confirmContradictoryUnits)}
                    onCheckedChange={(checked) =>
                      setFileCoordination(targetFile.id, { confirmContradictoryUnits: Boolean(checked) })
                    }
                  />
                  <span>{t('projectImport.coordination.confirmConflict')}</span>
                </label>
              )}
            </div>

            <Separator />

            <KnownDistanceCheckField
              measuredUnits={measuredUnits}
              knownMm={knownMm}
              activeCheck={ov?.knownDistanceCheck}
              onMeasuredChange={setMeasuredUnits}
              onKnownMmChange={setKnownMm}
              onRunCheck={runKnownDistanceCheck}
              onClear={() => {
                setMeasuredUnits('');
                setKnownMm('');
                setFileCoordination(targetFile.id, { knownDistanceCheck: null });
              }}
            />

            <Separator />

            <div className="space-y-2">
              <h4 className="text-xs font-semibold text-foreground">
                {t('projectImport.coordination.transformSection')}
              </h4>
              <div className="grid grid-cols-2 gap-2">
                <div className="col-span-2 space-y-1">
                  <Label htmlFor="coord-level-name" className="text-xs text-muted-foreground">
                    {t('projectImport.coordination.levelNameLabel')}
                  </Label>
                  <Input
                    id="coord-level-name"
                    value={levelInput}
                    onChange={(e) => setLevelInput(e.target.value)}
                    onBlur={commitTransforms}
                    placeholder={t('projectImport.coordination.levelNamePlaceholder')}
                    className="text-xs"
                  />
                </div>
                <div className="space-y-1">
                  <Label htmlFor="coord-tx" className="text-xs text-muted-foreground">
                    {t('projectImport.coordination.translationXLabel')}
                  </Label>
                  <Input
                    id="coord-tx"
                    type="number"
                    step="any"
                    value={txInput}
                    onChange={(e) => setTxInput(e.target.value)}
                    onBlur={commitTransforms}
                    className="font-mono text-xs tabular-nums"
                  />
                </div>
                <div className="space-y-1">
                  <Label htmlFor="coord-ty" className="text-xs text-muted-foreground">
                    {t('projectImport.coordination.translationYLabel')}
                  </Label>
                  <Input
                    id="coord-ty"
                    type="number"
                    step="any"
                    value={tyInput}
                    onChange={(e) => setTyInput(e.target.value)}
                    onBlur={commitTransforms}
                    className="font-mono text-xs tabular-nums"
                  />
                </div>
                <div className="space-y-1">
                  <Label htmlFor="coord-elev" className="text-xs text-muted-foreground">
                    {t('projectImport.coordination.elevationLabel')}
                  </Label>
                  <Input
                    id="coord-elev"
                    type="number"
                    step="any"
                    value={elevInput}
                    onChange={(e) => setElevInput(e.target.value)}
                    onBlur={commitTransforms}
                    className="font-mono text-xs tabular-nums"
                  />
                </div>
                <div className="space-y-1">
                  <Label htmlFor="coord-rot" className="text-xs text-muted-foreground">
                    {t('projectImport.coordination.rotationLabel')}
                  </Label>
                  <Input
                    id="coord-rot"
                    type="number"
                    step="any"
                    value={rotInput}
                    onChange={(e) => setRotInput(e.target.value)}
                    onBlur={commitTransforms}
                    className="font-mono text-xs tabular-nums"
                  />
                </div>
              </div>
            </div>

            {fileRegions.length > 0 && (
              <>
                <Separator />
                <div className="space-y-2" data-testid="coordination-regions-section">
                  <h4 className="text-xs font-semibold text-foreground">
                    {t('projectImport.coordination.regionsSection')}
                  </h4>
                  <ul className="space-y-2">
                    {fileRegions.map((region) => {
                      const regionOv = ov?.regions?.find((r) => r.regionId === region.regionId);
                      const activeRegionRole = regionOv?.role ?? region.role;
                      return (
                        <li
                          key={region.regionId}
                          className="space-y-1.5 rounded-md border border-border bg-muted p-2 text-xs"
                        >
                          <div className="flex items-center justify-between gap-2">
                            <div className="flex min-w-0 items-center gap-1.5">
                              <span className="font-mono text-xs font-medium text-foreground">
                                {region.regionId}
                              </span>
                              {region.roleConfidence === 'Uncertain' && (
                                <Badge variant="outline" className="border-status-amber-border bg-status-amber-bg px-1 py-0 text-xs font-medium text-status-amber">
                                  {t('projectImport.coordination.uncertainRoleBadge')}
                                </Badge>
                              )}
                            </div>
                            <span className="truncate text-xs text-muted-foreground">
                              {region.sampleText ?? `${region.elementCount} entities`}
                            </span>
                          </div>
                          {(region.roleUncertaintyReason || region.roleEvidence) && (
                            <p className="text-xs text-muted-foreground">
                              {region.roleUncertaintyReason ?? region.roleEvidence}
                            </p>
                          )}
                          <div className="grid grid-cols-3 gap-1.5">
                            <Select
                              value={activeRegionRole}
                              onValueChange={(value) =>
                                updateRegionOverride(region.regionId, { role: value as CadRegionRole })
                              }
                            >
                              <SelectTrigger
                                aria-label={t('projectImport.coordination.regionRoleLabel', { id: region.regionId })}
                                className="h-7 text-xs"
                              >
                                <SelectValue />
                              </SelectTrigger>
                              <SelectContent>
                                {REGION_ROLES.map((role) => (
                                  <SelectItem key={role} value={role}>
                                    {t(`projectImport.coordination.regionRoles.${role}`)}
                                  </SelectItem>
                                ))}
                              </SelectContent>
                            </Select>
                            <Input
                              value={regionOv?.levelName ?? region.assignedLevelName ?? ''}
                              onChange={(e) =>
                                updateRegionOverride(region.regionId, {
                                  levelName: e.target.value || null,
                                })
                              }
                              placeholder={t('projectImport.coordination.levelNameLabel')}
                              aria-label={t('projectImport.coordination.regionLevelLabel', { id: region.regionId })}
                              className="h-7 text-xs"
                            />
                            <Input
                              type="number"
                              step="any"
                              value={
                                regionOv?.elevationMm !== undefined && regionOv?.elevationMm !== null
                                  ? String(regionOv.elevationMm)
                                  : region.assignedElevationMm !== undefined && region.assignedElevationMm !== null
                                    ? String(region.assignedElevationMm)
                                    : ''
                              }
                              onChange={(e) =>
                                updateRegionOverride(region.regionId, {
                                  elevationMm: parseOptionalNumber(e.target.value),
                                })
                              }
                              placeholder={t('projectImport.coordination.elevationLabel')}
                              aria-label={t('projectImport.coordination.regionElevationLabel', { id: region.regionId })}
                              className="h-7 font-mono text-xs tabular-nums"
                            />
                          </div>
                        </li>
                      );
                    })}
                  </ul>
                </div>
              </>
            )}
          </div>
        </div>

        <SheetFooter className="shrink-0 border-t border-border bg-card">
          <Button
            type="button"
            size="sm"
            onClick={() => {
              commitTransforms();
              setEditingId(null);
            }}
          >
            {t('projectImport.coordination.applyAndClose')}
          </Button>
        </SheetFooter>
      </SheetContent>
    </Sheet>
  );
}
