import { useTranslation } from 'react-i18next';
import type { KnownDistanceCheck } from '@/shared/contracts/generated';
import { Badge } from '@/shared/ui/badge';
import { Button } from '@/shared/ui/button';
import { Input } from '@/shared/ui/input';
import { Label } from '@/shared/ui/label';

interface KnownDistanceCheckFieldProps {
  measuredUnits: string;
  knownMm: string;
  activeCheck: KnownDistanceCheck | null | undefined;
  onMeasuredChange: (value: string) => void;
  onKnownMmChange: (value: string) => void;
  onRunCheck: (applyDerivedScale: boolean) => void;
  onClear: () => void;
}

export function KnownDistanceCheckField({
  measuredUnits,
  knownMm,
  activeCheck,
  onMeasuredChange,
  onKnownMmChange,
  onRunCheck,
  onClear,
}: KnownDistanceCheckFieldProps) {
  const { t } = useTranslation();

  return (
    <div className="space-y-2">
      <h4 className="text-xs font-semibold text-foreground">
        {t('projectImport.coordination.knownDistanceSection')}
      </h4>
      <div className="grid grid-cols-2 gap-2">
        <div className="space-y-1">
          <Label htmlFor="coord-measured-units" className="text-[11px] text-muted-foreground">
            {t('projectImport.coordination.measuredUnitsLabel')}
          </Label>
          <Input
            id="coord-measured-units"
            type="number"
            step="any"
            min="0"
            value={measuredUnits}
            onChange={(e) => onMeasuredChange(e.target.value)}
            className="font-mono text-xs tabular-nums"
          />
        </div>
        <div className="space-y-1">
          <Label htmlFor="coord-known-mm" className="text-[11px] text-muted-foreground">
            {t('projectImport.coordination.knownMmLabel')}
          </Label>
          <Input
            id="coord-known-mm"
            type="number"
            step="any"
            min="0"
            value={knownMm}
            onChange={(e) => onKnownMmChange(e.target.value)}
            className="font-mono text-xs tabular-nums"
          />
        </div>
      </div>
      <div className="flex flex-wrap items-center gap-1.5">
        <Button type="button" size="xs" variant="outline" onClick={() => onRunCheck(false)}>
          {t('projectImport.coordination.checkDistance')}
        </Button>
        <Button type="button" size="xs" variant="secondary" onClick={() => onRunCheck(true)}>
          {t('projectImport.coordination.checkAndApply')}
        </Button>
        {activeCheck && (
          <Button type="button" size="xs" variant="ghost" onClick={onClear}>
            {t('projectImport.coordination.clearCheck')}
          </Button>
        )}
      </div>
      {activeCheck && (
        <Badge
          variant="outline"
          className={
            activeCheck.passed
              ? 'border-status-green-border bg-status-green-bg font-mono text-[11px] text-status-green'
              : 'border-status-red-border bg-status-red-bg font-mono text-[11px] text-status-red'
          }
        >
          {t(
            activeCheck.passed
              ? 'projectImport.coordination.knownCheckPassed'
              : 'projectImport.coordination.knownCheckFailed',
            {
              implied: activeCheck.impliedMillimetersPerUnit,
              err: activeCheck.relativeErrorPercent,
            },
          )}
        </Badge>
      )}
    </div>
  );
}
