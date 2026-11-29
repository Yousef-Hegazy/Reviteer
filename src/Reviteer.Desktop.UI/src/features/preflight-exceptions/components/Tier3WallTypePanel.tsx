import { useEffect, useState } from 'react';
import { CheckCircle2 } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { useDuplicateWallTypeMutation } from '@/features/preflight-exceptions/api/usePreflightExceptions';
import { usePreflightStore } from '@/features/preflight-exceptions/store/usePreflightStore';
import type { PreflightExceptionItem } from '@/features/preflight-exceptions/types';
import { Alert, AlertDescription } from '@/shared/ui/alert';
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

const BASE_WALL_TYPES = [
  'Basic Wall: Exterior 200mm',
  'Basic Wall: Interior 150mm',
  'Najdi Parapet 300mm',
] as const;

interface Tier3WallTypePanelProps {
  item: PreflightExceptionItem | null;
}

export function Tier3WallTypePanel({ item }: Tier3WallTypePanelProps) {
  const { t } = useTranslation();
  const duplicateMutation = useDuplicateWallTypeMutation();
  const savedAlert = usePreflightStore((s) => s.lastSavedProfileAlert);

  const detectedMm = item?.detectedThicknessMm ?? 235;
  const [sourceWallType, setSourceWallType] = useState<string>(BASE_WALL_TYPES[0]);
  const [newWallTypeName, setNewWallTypeName] = useState(`Reviteer_Wall_${detectedMm}mm`);
  const [thicknessMm, setThicknessMm] = useState(String(detectedMm));
  const [profileName, setProfileName] = useState('Riyadh Najdi Studio');

  useEffect(() => {
    const nextMm = item?.detectedThicknessMm ?? 235;
    setThicknessMm(String(nextMm));
    setNewWallTypeName(`Reviteer_Wall_${nextMm}mm`);
  }, [item]);

  const handleDuplicate = () => {
    duplicateMutation.mutate({
      sourceWallType,
      newWallTypeName: newWallTypeName.trim() || `Reviteer_Wall_${detectedMm}mm`,
      thicknessMm: Number(thicknessMm) || detectedMm,
      profileName: profileName.trim() || 'Riyadh Najdi Studio',
    });
  };

  return (
    <Card>
      <CardContent className="flex flex-col gap-3 p-4">
        <div className="flex items-center justify-between gap-2 text-xs">
          <span className="font-medium text-foreground">{t('preflight.tier3.heading')}</span>
          <span className="font-mono text-status-amber tabular-nums" dir="ltr">
            {detectedMm} mm
          </span>
        </div>

        <div className="flex flex-col gap-1">
          <Label htmlFor="tier3-source" className="text-xs text-muted-foreground">
            {t('preflight.tier3.sourceType')}
          </Label>
          <Select value={sourceWallType} onValueChange={setSourceWallType}>
            <SelectTrigger id="tier3-source" size="sm" className="w-full text-xs">
              <SelectValue />
            </SelectTrigger>
            <SelectContent>
              {BASE_WALL_TYPES.map((wallType) => (
                <SelectItem key={wallType} value={wallType}>
                  {wallType}
                </SelectItem>
              ))}
            </SelectContent>
          </Select>
        </div>

        <div className="grid grid-cols-3 gap-2">
          <div className="col-span-2 flex flex-col gap-1">
            <Label htmlFor="tier3-name" className="text-xs text-muted-foreground">
              {t('preflight.tier3.newTypeName')}
            </Label>
            <Input
              id="tier3-name"
              value={newWallTypeName}
              onChange={(e) => setNewWallTypeName(e.target.value)}
              className="h-8 font-mono text-xs"
            />
          </div>
          <div className="flex flex-col gap-1">
            <Label htmlFor="tier3-thickness" className="text-xs text-muted-foreground">
              {t('preflight.tier3.thicknessMm')}
            </Label>
            <Input
              id="tier3-thickness"
              type="number"
              dir="ltr"
              value={thicknessMm}
              onChange={(e) => setThicknessMm(e.target.value)}
              className="h-8 font-mono text-xs tabular-nums"
            />
          </div>
        </div>

        <div className="flex flex-col gap-1">
          <Label htmlFor="tier3-profile" className="text-xs text-muted-foreground">
            {t('preflight.tier3.profileName')}
          </Label>
          <Input
            id="tier3-profile"
            value={profileName}
            onChange={(e) => setProfileName(e.target.value)}
            className="h-8 text-xs"
          />
        </div>

        <Button
          type="button"
          size="sm"
          variant="default"
          disabled={duplicateMutation.isPending}
          onClick={handleDuplicate}
          className="w-full text-xs"
        >
          {t('preflight.tier3.duplicateAndSave')}
        </Button>

        {savedAlert && (
          <Alert className="border-status-green-border bg-status-green-bg py-2 text-status-green">
            <CheckCircle2 className="size-4" aria-hidden="true" />
            <AlertDescription className="text-xs text-status-green">
              {t('preflight.tier3.savedMessage', { detail: savedAlert })}
            </AlertDescription>
          </Alert>
        )}
      </CardContent>
    </Card>
  );
}
