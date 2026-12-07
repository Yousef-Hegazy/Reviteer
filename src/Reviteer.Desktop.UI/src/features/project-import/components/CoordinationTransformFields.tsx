import { useTranslation } from 'react-i18next';
import { Input } from '@/shared/ui/input';
import { Label } from '@/shared/ui/label';

export interface TransformInputs {
  level: string;
  tx: string;
  ty: string;
  elev: string;
  rot: string;
}

interface CoordinationTransformFieldsProps {
  values: TransformInputs;
  onChange: (key: keyof TransformInputs, value: string) => void;
  onCommit: () => void;
}

export function CoordinationTransformFields({ values, onChange, onCommit }: CoordinationTransformFieldsProps) {
  const { t } = useTranslation();
  return (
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
            value={values.level}
            onChange={(e) => onChange('level', e.target.value)}
            onBlur={onCommit}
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
            value={values.tx}
            onChange={(e) => onChange('tx', e.target.value)}
            onBlur={onCommit}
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
            value={values.ty}
            onChange={(e) => onChange('ty', e.target.value)}
            onBlur={onCommit}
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
            value={values.elev}
            onChange={(e) => onChange('elev', e.target.value)}
            onBlur={onCommit}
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
            value={values.rot}
            onChange={(e) => onChange('rot', e.target.value)}
            onBlur={onCommit}
            className="font-mono text-xs tabular-nums"
          />
        </div>
      </div>
    </div>
  );
}
