import { useTranslation } from 'react-i18next';
import { useApplyTier2SettingsMutation } from '@/features/preflight-exceptions/api/usePreflightExceptions';
import { usePreflightStore } from '@/features/preflight-exceptions/store/usePreflightStore';
import { Button } from '@/shared/ui/button';
import { Card, CardContent } from '@/shared/ui/card';
import { Input } from '@/shared/ui/input';
import { Label } from '@/shared/ui/label';
import { Slider } from '@/shared/ui/slider';
import { Switch } from '@/shared/ui/switch';

export function Tier2TolerancePanel() {
  const { t } = useTranslation();
  const settings = usePreflightStore((s) => s.tier2Settings);
  const updateSettings = usePreflightStore((s) => s.updateTier2Settings);
  const saveMutation = useApplyTier2SettingsMutation();

  return (
    <Card>
      <CardContent className="flex flex-col gap-3 p-4">
        <div className="flex flex-col gap-1">
          <Label htmlFor="tier2-template" className="text-xs text-muted-foreground">
            {t('preflight.tier2.templatePath')}
          </Label>
          <Input
            id="tier2-template"
            value={settings.templatePath}
            onChange={(e) => updateSettings({ templatePath: e.target.value })}
            className="h-8 font-mono text-xs"
          />
        </div>

        <div className="grid grid-cols-2 gap-2">
          <label className="flex items-center justify-between gap-2 rounded-md border px-2.5 py-1.5 text-xs">
            <span>{t('preflight.tier2.floorPlans')}</span>
            <Switch
              checked={settings.generateFloorPlans}
              onCheckedChange={(checked) => updateSettings({ generateFloorPlans: checked })}
            />
          </label>
          <label className="flex items-center justify-between gap-2 rounded-md border px-2.5 py-1.5 text-xs">
            <span>{t('preflight.tier2.elevations')}</span>
            <Switch
              checked={settings.generateElevations}
              onCheckedChange={(checked) => updateSettings({ generateElevations: checked })}
            />
          </label>
          <label className="flex items-center justify-between gap-2 rounded-md border px-2.5 py-1.5 text-xs">
            <span>{t('preflight.tier2.schedules')}</span>
            <Switch
              checked={settings.generateSchedules}
              onCheckedChange={(checked) => updateSettings({ generateSchedules: checked })}
            />
          </label>
          <label className="flex items-center justify-between gap-2 rounded-md border px-2.5 py-1.5 text-xs">
            <span>{t('preflight.tier2.annotations')}</span>
            <Switch
              checked={settings.generateAnnotations}
              onCheckedChange={(checked) => updateSettings({ generateAnnotations: checked })}
            />
          </label>
        </div>

        <div className="flex flex-col gap-2">
          <div className="flex items-center justify-between text-xs">
            <span className="text-muted-foreground">{t('preflight.tier2.gapTolerance')}</span>
            <span className="font-mono tabular-nums" dir="ltr">
              {settings.gapHealingToleranceMm} mm
            </span>
          </div>
          <Slider
            min={5}
            max={50}
            step={5}
            value={[settings.gapHealingToleranceMm]}
            onValueChange={([val]) => updateSettings({ gapHealingToleranceMm: val })}
          />
        </div>

        <div className="flex flex-col gap-2">
          <div className="flex items-center justify-between text-xs">
            <span className="text-muted-foreground">{t('preflight.tier2.wallPairingMax')}</span>
            <span className="font-mono tabular-nums" dir="ltr">
              {settings.wallPairingMaxThicknessMm} mm
            </span>
          </div>
          <Slider
            min={150}
            max={600}
            step={25}
            value={[settings.wallPairingMaxThicknessMm]}
            onValueChange={([val]) => updateSettings({ wallPairingMaxThicknessMm: val })}
          />
        </div>

        <Button
          type="button"
          size="sm"
          variant="secondary"
          disabled={saveMutation.isPending}
          onClick={() => saveMutation.mutate(settings)}
          className="w-full text-xs"
        >
          {t('preflight.tier2.saveSettings')}
        </Button>
      </CardContent>
    </Card>
  );
}
