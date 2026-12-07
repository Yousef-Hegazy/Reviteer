import { AlertTriangle, Check, Loader2, XCircle } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import type { PipelineStageItem } from '@/features/project-import/types';
import { cn } from '@/shared/ui/cn';

function StageMarker({ state }: { state: PipelineStageItem['state'] }) {
  if (state === 'completed') {
    return (
      <span className="flex size-4 shrink-0 items-center justify-center rounded-full bg-status-green text-primary-foreground">
        <Check className="size-2.5" aria-hidden="true" />
      </span>
    );
  }
  if (state === 'warning') {
    return (
      <span className="flex size-4 shrink-0 items-center justify-center rounded-full bg-status-amber text-primary-foreground">
        <AlertTriangle className="size-2.5" aria-hidden="true" />
      </span>
    );
  }
  if (state === 'failed') {
    return (
      <span className="flex size-4 shrink-0 items-center justify-center rounded-full bg-status-red text-primary-foreground">
        <XCircle className="size-2.5" aria-hidden="true" />
      </span>
    );
  }
  if (state === 'running') {
    return (
      <span className="flex size-4 shrink-0 items-center justify-center rounded-full bg-primary text-primary-foreground">
        <Loader2 className="size-2.5 animate-spin" aria-hidden="true" />
      </span>
    );
  }
  return <span className="size-4 shrink-0 rounded-full border border-border bg-card" />;
}

export function BuildStageList({ stages }: { stages: readonly PipelineStageItem[] }) {
  const { t } = useTranslation();
  return (
      <ul className="space-y-2">
        {stages.map((stage) => (
          <li key={stage.id} className="flex items-start gap-2">
            <div className="pt-0.5">
              <StageMarker state={stage.state} />
            </div>
            <div className="min-w-0">
              <p
                className={cn(
                  'text-xs font-medium leading-tight',
                  stage.state === 'running' ? 'text-primary' : 'text-foreground',
                )}
              >
                {t(`projectImport.stages.${stage.id}`)}
              </p>
              {stage.detail && (
                <p className="truncate font-mono text-xs text-muted-foreground">{stage.detail}</p>
              )}
            </div>
          </li>
        ))}
      </ul>
  );
}
